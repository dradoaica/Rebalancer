using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Resources;
using Rebalancer.LeaseCoordination.Store;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.LeaseCoordination.Roles;

internal class Coordinator
{
    // PRB-0011: the longest wait between two checks of the stop barrier (the fixed wait before 6.1), and how often stop
    // is requested again from the clients that have not confirmed it (every 12 checks of 5 s before 6.1)
    private static readonly TimeSpan MaxBarrierPollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopRequestRepeatInterval = TimeSpan.FromMinutes(1);

    // the rebalancer.backend tag of the telemetry (ADR-0022), e.g. "sqlserver" or "redis" (ADR-0029)
    private readonly string backend;
    private readonly IClientService clientService;
    private readonly LocalActivity localActivity;
    private readonly IRebalancerLogger logger;
    private readonly IResourceService resourceService;

    private readonly ResourceGroupStore store;

    // ADR-0026: the fencing token of the last completed rebalance; a new tenure is a change like any other
    private int balancedFencingToken;
    private List<Guid> knownClientIds;
    private List<string> knownResources;

    // PRB-0007: this node's own share of the last grant, waiting for OnAssignmentDelay
    private PendingStart? pendingStart;
    private bool stoppedDueToInternalErrorFlag;

    public Coordinator(
        string backend,
        IRebalancerLogger logger,
        IResourceService resourceService,
        IClientService clientService,
        ResourceGroupStore store
    )
    {
        this.backend = backend;
        this.logger = logger;
        this.resourceService = resourceService;
        this.clientService = clientService;
        this.store = store;
        localActivity = new LocalActivity(store);
        knownResources = new List<string>();
        knownClientIds = new List<Guid>();
    }

    public void SetStoppedDueToInternalErrorFlag() => stoppedDueToInternalErrorFlag = true;

    /// <summary>Forgets a grant whose start is still delayed (PRB-0007), e.g. when the node changes role.</summary>
    public void CancelPendingStart() => pendingStart = null;

    public async Task ExecuteCoordinatorRoleAsync(
        Guid coordinatorClientId,
        ClientEvent clientEvent,
        OnChangeActions onChangeActions,
        CancellationToken token
    )
    {
        var (self, reRegistered) = await localActivity.KeepAliveOrReRegisterAsync(
            clientService,
            logger,
            coordinatorClientId,
            clientEvent,
            onChangeActions
        );
        if (reRegistered)
        {
            // its local activity was stopped, so the group must be rebalanced
            stoppedDueToInternalErrorFlag = true;
        }

        // ADR-0026: act only while the lease names this client with the event's token; the event may have been queued
        // before a stall longer than the lease expiry. A separate call, not read in the keep-alive as ADR-0026's outline
        // (item 2) proposed: one more round trip per tick for the same check, kept per CR-0014
        if (clientService is IFencedClientService fenced &&
            !await fenced.HoldsLeaseAsync(clientEvent.ResourceGroup, coordinatorClientId, clientEvent.FencingToken))
        {
            await StepDownAsync(coordinatorClientId, clientEvent, onChangeActions);
            return;
        }

        // ADR-0014: expire records of nodes that stopped sending keep-alives long ago (guarded by the fencing token).
        // Housekeeping only: a failure (e.g. a SQL login without DELETE) must not stop coordination. Before the client
        // read since 7.0: a record older than the retention is not live either way, and a client service may refuse to
        // read a group because of such a record (Redis, ADR-0047: a 6.x record that was never stopped)
        try
        {
            await clientService.DeleteExpiredClientsAsync(
                clientEvent.ResourceGroup,
                coordinatorClientId,
                clientEvent.FencingToken,
                clientEvent.ClientRecordRetention
            );
        }
        catch (Exception e)
        {
            logger.Warn(
                coordinatorClientId.ToString(),
                $"COORDINATOR: Could not expire stale client records: {e.Message}"
            );
        }

        var resourcesNow = (await resourceService.GetResourcesAsync(clientEvent.ResourceGroup))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        var clientsNow = await GetLiveClientsAsync(clientEvent, coordinatorClientId);
        var clientIds = clientsNow.Select(x => x.ClientId).ToList();
        clientIds.Add(coordinatorClientId);

        if (clientsNow.Any(x => x.FencingToken > clientEvent.FencingToken))
        {
            await StepDownAsync(coordinatorClientId, clientEvent, onChangeActions);
            return;
        }

        if (self.ClientStatus == ClientStatus.Terminated || stoppedDueToInternalErrorFlag)
        {
            stoppedDueToInternalErrorFlag = false;
            await clientService.SetClientStatusAsync(coordinatorClientId, ClientStatus.Waiting);
            logger.Debug(coordinatorClientId.ToString(), "Status change: COORDINATOR was terminated due to an error");
            await TriggerRebalancingAsync(
                coordinatorClientId,
                clientEvent,
                clientsNow,
                resourcesNow,
                onChangeActions,
                token
            );
            return;
        }

        var change = ChangeSinceLastRebalance(clientEvent, resourcesNow, clientIds, clientsNow);
        if (change != null)
        {
            logger.Debug(coordinatorClientId.ToString(), change);
            await TriggerRebalancingAsync(
                coordinatorClientId,
                clientEvent,
                clientsNow,
                resourcesNow,
                onChangeActions,
                token
            );
        }
        else if (pendingStart is { } pending)
        {
            await StartPendingIfDueAsync(coordinatorClientId, pending, clientEvent, onChangeActions, token);
        }
    }

    // what makes this tick rebalance, as the debug line to log; null when nothing changed since the last rebalance
    private string? ChangeSinceLastRebalance(
        ClientEvent clientEvent,
        List<string> resourcesNow,
        List<Guid> clientIds,
        List<Client> clientsNow
    )
    {
        if (!knownResources.OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(resourcesNow.OrderBy(x => x, StringComparer.Ordinal)))
        {
            return
                $"Resource change: Old: {string.Join(",", knownResources.OrderBy(x => x, StringComparer.Ordinal))} New: {string.Join(",", resourcesNow.OrderBy(x => x, StringComparer.Ordinal))}";
        }

        if (!knownClientIds.OrderBy(x => x).SequenceEqual(clientIds.OrderBy(x => x)))
        {
            return
                $"Client change: Old: {string.Join(",", knownClientIds.OrderBy(x => x))} New: {string.Join(",", clientIds.OrderBy(x => x))}";
        }

        // ADR-0026: a new tenure is a change like any other
        if (balancedFencingToken != clientEvent.FencingToken)
        {
            return $"Tenure change: Old fencing token: {balancedFencingToken} New: {clientEvent.FencingToken}";
        }

        // PRB-0005: a client that is stopped and not granted needs an assignment, e.g. one that restarted after an
        // error between two ticks of this coordinator
        if (clientsNow.Any(x =>
                x.ClientStatus == ClientStatus.Waiting && x.CoordinatorStatus == CoordinatorStatus.StopActivity
            ))
        {
            return "Client waiting for an assignment";
        }

        return null;
    }

    // PRB-0007: the own share starts on the first tick, under the lease that granted it, after OnAssignmentDelay
    private async Task StartPendingIfDueAsync(
        Guid coordinatorClientId,
        PendingStart pending,
        ClientEvent clientEvent,
        OnChangeActions onChangeActions,
        CancellationToken token
    )
    {
        if (pending.FencingToken != clientEvent.FencingToken)
        {
            pendingStart = null;
            return;
        }

        if (pending.Elapsed < clientEvent.OnAssignmentDelay || token.IsCancellationRequested)
        {
            return;
        }

        var resourcesToStart = pending.Resources;
        pendingStart = null;
        await StartLocalHandlersAsync(coordinatorClientId, resourcesToStart, onChangeActions);
    }

    private async Task StartLocalHandlersAsync(
        Guid coordinatorClientId,
        List<string> resourcesToStart,
        OnChangeActions onChangeActions
    )
    {
        store.SetResources(
            new SetResourcesRequest
            {
                AssignmentStatus = AssignmentStatus.ResourcesAssigned,
                Resources = resourcesToStart,
            }
        );

        // mark the local client active so that, if this node is demoted, the next coordinator stops it
        await clientService.SetClientStatusAsync(coordinatorClientId, ClientStatus.Active);
        localActivity.Start(onChangeActions, resourcesToStart);

        logger.Debug(coordinatorClientId.ToString(), "COORDINATOR: Local client started");
    }

    private async Task<List<Client>> GetLiveClientsAsync(ClientEvent clientEvent, Guid coordinatorClientId)
    {
        var allClientsNow = (await clientService.GetActiveClientsAsync(clientEvent.ResourceGroup))
            .Where(x => x.ClientId != coordinatorClientId)
            .ToList();

        var liveClientsNow = allClientsNow.Where(x => x.TimeNow - x.LastKeepAlive < clientEvent.KeepAliveExpiryPeriod)
            .ToList();

        return liveClientsNow;
    }

    // telemetry (ADR-0022): one activity and one outcome per rebalance; an exception counts as aborted
    private async Task TriggerRebalancingAsync(
        Guid coordinatorClientId,
        ClientEvent clientEvent,
        List<Client> clients,
        List<string> resources,
        OnChangeActions onChangeActions,
        CancellationToken token
    )
    {
        using var activity = RebalancerTelemetry.StartRebalance(
            backend,
            clientEvent.ResourceGroup,
            RebalancerTelemetry.FencingTokenTag,
            clientEvent.FencingToken
        );
        var completed = false;
        try
        {
            completed = await RebalanceAsync(
                coordinatorClientId,
                clientEvent,
                clients,
                resources,
                onChangeActions,
                token
            );
        }
        finally
        {
            RebalancerTelemetry.RecordRebalance(backend, clientEvent.ResourceGroup, completed);
        }
    }

    // returns true when resources were granted, false when the rebalance stopped early
    private async Task<bool> RebalanceAsync(
        Guid coordinatorClientId,
        ClientEvent clientEvent,
        List<Client> clients,
        List<string> resources,
        OnChangeActions onChangeActions,
        CancellationToken token
    )
    {
        logger.Info(coordinatorClientId.ToString(), "---------- Rebalancing triggered -----------");
        pendingStart = null;

        // ADR-0046: what each node holds before the stop, so the new allocation can keep it there (the followers'
        // records as read at the start of this tick; this node's own share from its store, which the stop clears)
        var held = clients.Where(x => x.CoordinatorStatus == CoordinatorStatus.ResourcesGranted)
            .ToDictionary(x => x.ClientId, x => x.AssignedResources.ToList());
        held[coordinatorClientId] = store.GetResources().Resources;

        // request stop of all clients
        logger.Info(coordinatorClientId.ToString(), "COORDINATOR: Requested stop");
        if (clients.Any())
        {
            var result = await StopActivityAsync(coordinatorClientId, clientEvent, clients);
            if (result == ModifyClientResult.FencingTokenViolation)
            {
                await StepDownAsync(coordinatorClientId, clientEvent, onChangeActions);
                return false;
            }

            if (result == ModifyClientResult.Error)
            {
                logger.Error(coordinatorClientId.ToString(), "COORDINATOR: Rebalancing error");
                return false;
            }
        }

        await StopUnresponsiveClientsAsync(coordinatorClientId, clientEvent);

        // PRB-0012: the store's time once the stop is recorded. A follower reads its grant in the keep-alive and records
        // Active later; a record read in between says Waiting although the follower is about to start. A client counts
        // as stopped only with a keep-alive after this time: its tick began after the stop was recorded, so the tick
        // that read the grant is over and its Active, if any, has landed. Keep-alives and TimeNow use the store's clock
        var stopRecordedAt = (await clientService.GetActiveClientsAsync(clientEvent.ResourceGroup))
            .Select(x => x.TimeNow)
            .DefaultIfEmpty(DateTime.MinValue)
            .Max();
        if (stopRecordedAt == DateTime.MinValue)
        {
            // the coordinator's own record is always among them, so no time means the client service sets no TimeNow
            logger.Warn(
                coordinatorClientId.ToString(),
                "COORDINATOR: the client service returns no TimeNow; the stop barrier cannot tell a follower that is still starting its handlers from a stopped one (PRB-0012)"
            );
        }

        // stop all resource activity in local coordinator client, and record it like a follower would: a successor
        // coordinator's stop barrier then waits for this node too if it loses the lease before resources are granted
        localActivity.Stop(onChangeActions);
        await clientService.SetClientStatusAsync(coordinatorClientId, ClientStatus.Waiting);

        // wait for all live clients to confirm stopped. PRB-0011: a follower confirms at its next tick, so check once
        // per tick interval (at most every 5 s)
        var pollInterval = clientEvent.TickInterval > TimeSpan.Zero && clientEvent.TickInterval < MaxBarrierPollInterval
            ? clientEvent.TickInterval : MaxBarrierPollInterval;
        var sinceStopRequest = Stopwatch.StartNew();
        var allClientsWaiting = false;
        List<Client> clientsNow = [];
        while (!allClientsWaiting && !token.IsCancellationRequested)
        {
            await WaitFor(pollInterval, token);
            clientsNow = await GetLiveClientsAsync(clientEvent, coordinatorClientId);
            if (!clientsNow.Any())
            {
                allClientsWaiting = true;
            }
            else
            {
                allClientsWaiting = clientsNow.All(x =>
                    x.ClientStatus == ClientStatus.Waiting && x.LastKeepAlive > stopRecordedAt
                );
            }

            if (!allClientsWaiting && sinceStopRequest.Elapsed >= StopRequestRepeatInterval)
            {
                sinceStopRequest.Restart();
                logger.Warn(
                    coordinatorClientId.ToString(),
                    "COORDINATOR: May be stuck waiting for all live clients to confirm stopped, request stop of the remaining clients!!!"
                );
                // a Waiting client without a keep-alive since the stop has nothing to be told again
                var clientsRemaining = clientsNow.Where(x => x.ClientStatus != ClientStatus.Waiting).ToList();
                if (clientsRemaining.Any())
                {
                    var result = await StopActivityAsync(coordinatorClientId, clientEvent, clientsRemaining);
                    if (result == ModifyClientResult.FencingTokenViolation)
                    {
                        await StepDownAsync(coordinatorClientId, clientEvent, onChangeActions);
                        return false;
                    }

                    if (result == ModifyClientResult.Error)
                    {
                        logger.Error(coordinatorClientId.ToString(), "COORDINATOR: Rebalancing error");
                        return false;
                    }
                }
            }
        }

        logger.Info(coordinatorClientId.ToString(), "COORDINATOR: Stop confirmed");

        // assign resources first to coordinator then to other live clients
        if (token.IsCancellationRequested)
        {
            return false;
        }

        if (allClientsWaiting)
        {
            // ADR-0046: an even split that keeps as many resources as possible where they were
            var order = new List<Guid>
            {
                coordinatorClientId,
            };
            order.AddRange(clientsNow.Select(x => x.ClientId));
            var allocation = StickyAllocation.Allocate(resources, order, held);

            // the coordinator's request first, and it must stay first: Redis writes the records one at a time and keeps
            // those written before a failure (ADR-0036), so this node's record must not keep its earlier grant while a
            // follower's has a new one
            var clientStartRequests = order.Select(x =>
                    {
                        var request = new ClientStartRequest
                        {
                            ClientId = x,
                        };
                        request.AssignedResources.AddRange(allocation[x]);
                        return request;
                    }
                )
                .ToList();
            var coordinatorRequest = clientStartRequests[0];

            if (token.IsCancellationRequested)
            {
                return false;
            }

            logger.Info(coordinatorClientId.ToString(), "COORDINATOR: Resources assigned");
            var startedAt = Stopwatch.GetTimestamp();
            var startResult = await StartActivityAsync(coordinatorClientId, clientEvent, clientStartRequests);
            if (startResult == ModifyClientResult.FencingTokenViolation)
            {
                await StepDownAsync(coordinatorClientId, clientEvent, onChangeActions);
                return false;
            }

            if (startResult == ModifyClientResult.Error)
            {
                logger.Error(coordinatorClientId.ToString(), "COORDINATOR: Rebalancing error");
                return false;
            }

            // ADR-0049: the grant is written only while this node holds the lease; its keep-alive is from before the barrier
            store.Contact.Confirm(startedAt, clientEvent.KeepAliveExpiryPeriod);

            if (clientEvent.OnAssignmentDelay > TimeSpan.Zero)
            {
                // PRB-0007: the record stays Waiting until the handlers start, so a rebalance meanwhile need not wait
                pendingStart = new PendingStart(coordinatorRequest.AssignedResources, clientEvent.FencingToken);
                logger.Debug(
                    coordinatorClientId.ToString(),
                    $"COORDINATOR: Delaying on start for {(int)clientEvent.OnAssignmentDelay.TotalMilliseconds}ms"
                );
            }
            else
            {
                await StartLocalHandlersAsync(
                    coordinatorClientId,
                    coordinatorRequest.AssignedResources,
                    onChangeActions
                );
            }

            var clientIds = clientsNow.Select(x => x.ClientId).ToList();
            clientIds.Add(coordinatorClientId);
            knownClientIds = clientIds;
            knownResources = resources;
            balancedFencingToken = clientEvent.FencingToken;
            logger.Info(coordinatorClientId.ToString(), "---------- Activity Started -----------");
            return true;
        }

        // log it
        logger.Info(coordinatorClientId.ToString(), "!!!");
        return false;
    }

    // ADR-0026: the one way a fenced-out coordinator (lost lease, or a newer token on a record) steps down. It stops its
    // own handlers and records Waiting, as at the start of a rebalance (PRB-0001), so a newer coordinator's barrier
    // waits for this node too; the leadership task then asks for the lease again.
    private async Task StepDownAsync(Guid coordinatorClientId, ClientEvent clientEvent, OnChangeActions onChangeActions)
    {
        clientEvent.CoordinatorToken!.FencingTokenViolation = true; // a coordinator's event always carries one
        pendingStart = null;
        logger.Info(coordinatorClientId.ToString(), "COORDINATOR: Fenced out by a newer coordinator, stepping down");
        localActivity.StopIfAssigned(onChangeActions);
        await clientService.SetClientStatusAsync(coordinatorClientId, ClientStatus.Waiting);
    }

    // ADR-0026: coordinator writes carry the lease guard where the client service supports it
    private Task<ModifyClientResult> StopActivityAsync(
        Guid coordinatorClientId,
        ClientEvent clientEvent,
        List<Client> targets
    ) =>
        clientService is IFencedClientService fenced
            ? fenced.StopActivityAsync(
                clientEvent.ResourceGroup,
                coordinatorClientId,
                clientEvent.FencingToken,
                targets
            ) : clientService.StopActivityAsync(clientEvent.FencingToken, targets);

    private Task<ModifyClientResult> StartActivityAsync(
        Guid coordinatorClientId,
        ClientEvent clientEvent,
        List<ClientStartRequest> requests
    ) =>
        clientService is IFencedClientService fenced
            ? fenced.StartActivityAsync(
                clientEvent.ResourceGroup,
                coordinatorClientId,
                clientEvent.FencingToken,
                requests
            ) : clientService.StartActivityAsync(clientEvent.FencingToken, requests);

    private async Task WaitFor(TimeSpan waitPeriod, CancellationToken rebalancingToken)
    {
        try
        {
            await Task.Delay(waitPeriod, rebalancingToken);
        }
        catch (TaskCanceledException)
        {
        }
    }

    // ADR-0019 (PRB-0003): a client whose keep-alive expired may only be paused. If its record still grants resources,
    // a resumed follower would keep them although they are reassigned below; recording StopActivity makes it stop at
    // its first tick through the normal follower path. A violation here is not fatal: a row can disappear between the
    // read and the stop (e.g. a clean stop deletes it), and a real fencing violation is caught again when resources are
    // granted with the same fencing token.
    private async Task StopUnresponsiveClientsAsync(Guid coordinatorClientId, ClientEvent clientEvent)
    {
        var unresponsive = (await clientService.GetActiveClientsAsync(clientEvent.ResourceGroup)).Where(x =>
                x.ClientId != coordinatorClientId &&
                x.TimeNow - x.LastKeepAlive >= clientEvent.KeepAliveExpiryPeriod &&
                x.CoordinatorStatus == CoordinatorStatus.ResourcesGranted
            )
            .ToList();
        if (!unresponsive.Any())
        {
            return;
        }

        var result = await StopActivityAsync(coordinatorClientId, clientEvent, unresponsive);
        if (result != ModifyClientResult.Ok)
        {
            logger.Warn(
                coordinatorClientId.ToString(),
                $"COORDINATOR: Could not record stop for unresponsive clients ({result})"
            );
        }
    }
}
