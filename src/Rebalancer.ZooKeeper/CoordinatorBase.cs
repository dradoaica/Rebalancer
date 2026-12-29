using org.apache.zookeeper;
using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.ZooKeeper.ResourceBarrier;
using Rebalancer.ZooKeeper.ResourceManagement;
using Rebalancer.ZooKeeper.Zk;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.ZooKeeper;

/// <summary>
///     What the coordinators of both rebalancing modes share (ADR-0050): taking the epoch, the event loop, the
///     watcher, the clean-up, and whether a rebalance is needed. A mode supplies the rebalance itself. Only this package
///     can derive from it.
/// </summary>
public abstract class CoordinatorBase : Watcher, ICoordinator
{
    private protected readonly string clientId;
    private protected readonly CancellationToken coordinatorToken;
    private readonly Stopwatch disconnectedTimer;
    private readonly BlockingCollection<CoordinatorEvent> events;
    private protected readonly IRebalancerLogger logger;
    private readonly TimeSpan minimumRebalancingInterval;
    private protected readonly TimeSpan onStartDelay;
    private readonly TimeSpan sessionTimeout;
    private protected readonly ResourceManager store;
    private protected readonly IZooKeeperService zooKeeperService;

    // telemetry (ADR-0022): the epoch this coordinator holds, and its group (set by the provider; not public API)
    private int coordinatorEpoch;
    private bool ignoreWatches;
    private RebalancingResult? lastRebalancingResult;
    private CancellationTokenSource rebalancingCts;
    private Task? rebalancingTask;
    private protected int resourcesVersion;

    private protected CoordinatorBase(
        IZooKeeperService zooKeeperService,
        IRebalancerLogger logger,
        ResourceManager store,
        string clientId,
        TimeSpan minimumRebalancingInterval,
        TimeSpan sessionTimeout,
        TimeSpan onStartDelay,
        CancellationToken coordinatorToken
    )
    {
        this.zooKeeperService = zooKeeperService;
        this.logger = logger;
        this.store = store;
        this.clientId = clientId;
        this.minimumRebalancingInterval = minimumRebalancingInterval;
        this.sessionTimeout = sessionTimeout;
        this.onStartDelay = onStartDelay;
        this.coordinatorToken = coordinatorToken;

        rebalancingCts = new CancellationTokenSource();
        events = new BlockingCollection<CoordinatorEvent>();
        disconnectedTimer = new Stopwatch();
    }

    internal string ResourceGroup { get; set; } = string.Empty;

    public async Task<BecomeCoordinatorResult> BecomeCoordinatorAsync(int currentEpoch)
    {
        try
        {
            ignoreWatches = false;
            store.Resume(); // PRB-0021: as in FollowerBase.BecomeFollowerAsync
            coordinatorEpoch = await zooKeeperService.IncrementAndWatchEpochAsync(currentEpoch, this);
            await zooKeeperService.WatchNodesAsync(this);

            var getResourcesRes = await zooKeeperService.GetResourcesAsync(this, null);
            resourcesVersion = getResourcesRes.Version;
            await ReadGroupStateAsync();
        }
        catch (ZkStaleVersionException e)
        {
            logger.Error(clientId, "Could not become coordinator as a stale version number was used", e);
            return BecomeCoordinatorResult.StaleEpoch;
        }
        catch (ZkInvalidOperationException e)
        {
            logger.Error(clientId, "Could not become coordinator as an invalid ZooKeeper operation occurred", e);
            return BecomeCoordinatorResult.Error;
        }

        events.Add(CoordinatorEvent.RebalancingTriggered);
        return BecomeCoordinatorResult.Ok;
    }

    public async Task<CoordinatorExitReason> StartEventLoopAsync()
    {
        Stopwatch rebalanceTimer = new();

        while (!coordinatorToken.IsCancellationRequested)
        {
            if (disconnectedTimer.IsRunning && disconnectedTimer.Elapsed > sessionTimeout)
            {
                zooKeeperService.SessionExpired();
                await CleanUpAsync();
                return CoordinatorExitReason.SessionExpired;
            }

            if (events.TryTake(out var coordinatorEvent))
            {
                switch (coordinatorEvent)
                {
                    case CoordinatorEvent.SessionExpired:
                        zooKeeperService.SessionExpired();
                        await CleanUpAsync();
                        return CoordinatorExitReason.SessionExpired;

                    case CoordinatorEvent.NoLongerCoordinator:
                        await CleanUpAsync();
                        return CoordinatorExitReason.NoLongerCoordinator;

                    case CoordinatorEvent.PotentialInconsistentState:
                        await CleanUpAsync();
                        return CoordinatorExitReason.PotentialInconsistentState;

                    case CoordinatorEvent.FatalError:
                        await CleanUpAsync();
                        return CoordinatorExitReason.FatalError;

                    case CoordinatorEvent.RebalancingTriggered:
                        if (events.Any())
                        {
                            // skip this event. All other events take precedence over rebalancing
                            // there may be multiple rebalancing events, so if the events collection
                            // consists only of rebalancing events then we'll just process the last one
                        }
                        else if (!rebalanceTimer.IsRunning || rebalanceTimer.Elapsed > minimumRebalancingInterval)
                        {
                            await CancelRebalancingIfInProgressAsync();
                            rebalanceTimer.Reset();
                            rebalanceTimer.Start();
                            logger.Info(clientId, "Coordinator - Rebalancing triggered");
                            rebalancingTask = Task.Run(async () => await TriggerRebalancing(rebalancingCts.Token));
                        }
                        else
                        {
                            // if enough time has not passed since the last rebalancing just readd it
                            events.Add(CoordinatorEvent.RebalancingTriggered);
                        }

                        break;
                    default:
                        await CleanUpAsync();
                        return CoordinatorExitReason.PotentialInconsistentState;
                }
            }

            await WaitFor(TimeSpan.FromSeconds(1));
        }

        if (coordinatorToken.IsCancellationRequested)
        {
            // PRB-0014: the handlers stop before the session goes; closing it frees this client's resources
            try
            {
                await CleanUpAsync();
            }
            catch (TerminateClientException e)
            {
                // a stop handler failed; the client is stopping anyway and reports Stopped, as before 7.1
                logger.Error(clientId, "Coordinator - A stop handler failed during a clean stop", e);
            }

            await zooKeeperService.CloseSessionAsync();
            return CoordinatorExitReason.Cancelled;
        }

        return CoordinatorExitReason.PotentialInconsistentState; // if this happens then we have a correctness bug
    }

    // very important that this method does not throw any exceptions as it is called from the zookeeper library
    public override async Task process(WatchedEvent @event)
    {
        if (coordinatorToken.IsCancellationRequested || ignoreWatches)
        {
            return;
        }

        if (@event.getPath() != null)
        {
            logger.Info(
                clientId,
                $"Coordinator - KEEPER EVENT {@event.getState()} - {@event.get_Type()} - {@event.getPath()}"
            );
        }
        else
        {
            logger.Info(clientId, $"Coordinator - KEEPER EVENT {@event.getState()} - {@event.get_Type()}");
        }

        switch (@event.getState())
        {
            case Event.KeeperState.Expired:
                events.Add(CoordinatorEvent.SessionExpired);
                break;
            case Event.KeeperState.Disconnected:
                if (!disconnectedTimer.IsRunning)
                {
                    disconnectedTimer.Start();
                    // ADR-0028: stop the handlers now, before ZooKeeper can expire the session
                    store.Suspend(clientId, "Coordinator");
                }

                break;
            case Event.KeeperState.ConnectedReadOnly:
            case Event.KeeperState.SyncConnected:
                if (disconnectedTimer.IsRunning)
                {
                    disconnectedTimer.Reset();
                    store.Resume();
                    // ADR-0028: the session survived; restart the handlers of its own share
                    _ = RestartOwnShareAfterResumeAsync();
                }

                if (@event.getPath() != null)
                {
                    if (@event.get_Type() == Event.EventType.NodeDataChanged)
                    {
                        if (@event.getPath().EndsWith("epoch"))
                        {
                            events.Add(CoordinatorEvent.NoLongerCoordinator);
                        }
                    }
                    else if (@event.get_Type() == Event.EventType.NodeChildrenChanged)
                    {
                        if (@event.getPath().EndsWith("resources"))
                        {
                            events.Add(CoordinatorEvent.RebalancingTriggered);
                        }
                        else if (@event.getPath().EndsWith("clients"))
                        {
                            events.Add(CoordinatorEvent.RebalancingTriggered);
                        }
                    }
                }

                break;
            default:
                logger.Error(
                    clientId,
                    $"Coordinator - Currently this library does not support ZooKeeper state {@event.getState()}"
                );
                events.Add(CoordinatorEvent.PotentialInconsistentState);
                break;
        }

        await Task.Yield();
    }

    /// <summary>The rebalance of this mode.</summary>
    private protected abstract Task<RebalancingResult> RebalanceAsync(CancellationToken rebalancingToken);

    /// <summary>Reads what the mode needs besides the resources, after the epoch is taken.</summary>
    private protected virtual Task ReadGroupStateAsync() => Task.CompletedTask;

    private protected void RequestRebalancing() => events.Add(CoordinatorEvent.RebalancingTriggered);

    private protected static async Task WaitFor(TimeSpan waitPeriod, CancellationToken rebalancingToken)
    {
        try
        {
            await Task.Delay(waitPeriod, rebalancingToken);
        }
        catch (TaskCanceledException)
        {
        }
    }

    private protected static string GetClientId(string clientPath) =>
        clientPath.Substring(clientPath.LastIndexOf("/", StringComparison.Ordinal) + 1);

    // round robin, in the order ZooKeeper lists the clients
    private protected static List<ResourceAssignment> AssignRoundRobin(
        ResourcesZnode resources,
        ClientsZnode clients
    ) =>
        resources.Resources.Select((resource, i) => new ResourceAssignment
                {
                    ClientId = GetClientId(clients.ClientPaths[i % clients.ClientPaths.Count]),
                    Resource = resource,
                }
            )
            .ToList();

    private protected bool IsRebalancingRequired(ClientsZnode clients, ResourcesZnode resources)
    {
        // if this is the first rebalancing as coordinator or the last one was not successful then rebalancing is required
        if (store.GetAssignmentStatus() == AssignmentStatus.NoAssignmentYet ||
            !lastRebalancingResult.HasValue ||
            (lastRebalancingResult.Value != RebalancingResult.Complete &&
             lastRebalancingResult.Value != RebalancingResult.NotRequired))
        {
            return true;
        }

        // any change to resources requires a rebalancing
        if (resources.HasResourceChange())
        {
            return true;
        }

        // given a client was either added or removed

        // if there are less clients than resources then we require a rebalancing
        if (clients.ClientPaths.Count < resources.Resources.Count)
        {
            return true;
        }

        // given we have an equal or greater number clients than resources

        // if an existing client is currently assigned more than one resource we require a rebalancing
        if (resources.ResourceAssignments.Assignments.GroupBy(x => x.ClientId).Any(x => x.Count() > 1))
        {
            return true;
        }

        // given all existing assignments are one client to one resource

        // if any client for the existing assignments is no longer around then we require a rebalancing
        var clientIds = clients.ClientPaths.Select(GetClientId).ToList();
        foreach (var assignment in resources.ResourceAssignments.Assignments)
        {
            if (!clientIds.Contains(assignment.ClientId, StringComparer.Ordinal))
            {
                return true;
            }
        }

        // otherwise no rebalancing is required
        return false;
    }

    private async Task TriggerRebalancing(CancellationToken rebalancingToken)
    {
        using var activity = RebalancerTelemetry.StartRebalance(
            "zookeeper",
            ResourceGroup,
            RebalancerTelemetry.EpochTag,
            coordinatorEpoch
        );
        try
        {
            await zooKeeperService.WatchResourcesChildrenAsync(this);
            await zooKeeperService.WatchNodesAsync(this);

            var result = await RebalanceAsync(rebalancingToken);
            switch (result)
            {
                case RebalancingResult.Complete:
                    logger.Info(clientId, "Coordinator - Rebalancing complete");
                    break;
                case RebalancingResult.Cancelled:
                    logger.Info(clientId, "Coordinator - Rebalancing cancelled");
                    break;
                case RebalancingResult.NotRequired:
                    logger.Info(clientId, "Coordinator - Rebalancing not required");
                    break;
            }

            lastRebalancingResult = result;
        }
        catch (ZkSessionExpiredException e)
        {
            lastRebalancingResult = RebalancingResult.Failed;
            logger.Error(clientId, "Coordinator - The current session has expired", e);
            events.Add(CoordinatorEvent.SessionExpired);
        }
        catch (ZkStaleVersionException e)
        {
            lastRebalancingResult = RebalancingResult.Failed;
            logger.Error(clientId, "Coordinator - A stale znode version was used, aborting rebalancing.", e);
            events.Add(CoordinatorEvent.NoLongerCoordinator);
        }
        catch (ZkInvalidOperationException e)
        {
            lastRebalancingResult = RebalancingResult.Failed;
            logger.Error(clientId, "Coordinator - An invalid ZooKeeper operation occurred, aborting rebalancing.", e);
            events.Add(CoordinatorEvent.PotentialInconsistentState);
        }
        catch (InconsistentStateException e)
        {
            lastRebalancingResult = RebalancingResult.Failed;
            logger.Error(
                clientId,
                "Coordinator - An error occurred potentially leaving the client in an inconsistent state, aborting rebalancing.",
                e
            );
            events.Add(CoordinatorEvent.PotentialInconsistentState);
        }
        catch (TerminateClientException e)
        {
            lastRebalancingResult = RebalancingResult.Failed;
            logger.Error(clientId, "Coordinator - A fatal error has occurred, aborting rebalancing.", e);
            events.Add(CoordinatorEvent.FatalError);
        }
        catch (ZkOperationCancelledException)
        {
            lastRebalancingResult = RebalancingResult.Cancelled;
            logger.Warn(clientId, "Coordinator - Rebalancing cancelled");
        }
        catch (Exception e)
        {
            lastRebalancingResult = RebalancingResult.Failed;
            logger.Error(clientId, "Coordinator - An unexpected error has occurred, aborting rebalancing.", e);
            events.Add(CoordinatorEvent.PotentialInconsistentState);
        }

        // a rebalance that was not required did not run, so it is not counted
        if (lastRebalancingResult != RebalancingResult.NotRequired)
        {
            RebalancerTelemetry.RecordRebalance(
                "zookeeper",
                ResourceGroup,
                lastRebalancingResult == RebalancingResult.Complete
            );
        }
    }

    private async Task RestartOwnShareAfterResumeAsync()
    {
        try
        {
            await store.RestartAfterResumeAsync(clientId, "Coordinator");
        }
        catch (TerminateClientException)
        {
            events.Add(CoordinatorEvent.FatalError);
        }
    }

    private async Task CleanUpAsync()
    {
        try
        {
            ignoreWatches = true;
            await CancelRebalancingIfInProgressAsync();
        }
        finally
        {
            await store.InvokeOnStopActionsAsync(clientId, "Coordinator");
        }
    }

    private async Task CancelRebalancingIfInProgressAsync()
    {
        if (rebalancingTask != null && !rebalancingTask.IsCompleted)
        {
            logger.Info(clientId, "Coordinator - Cancelling the rebalancing that is in progress");
            rebalancingCts.Cancel();
            try
            {
                await rebalancingTask; // might need to put a time limit on this
            }
            catch (Exception ex)
            {
                logger.Error(clientId, "Coordinator - Errored on cancelling rebalancing", ex);
                events.Add(CoordinatorEvent.PotentialInconsistentState);
            }

            rebalancingCts.Dispose();
            rebalancingCts = new CancellationTokenSource(); // reset cts
        }
    }

    private async Task WaitFor(TimeSpan waitPeriod)
    {
        try
        {
            await Task.Delay(waitPeriod, coordinatorToken);
        }
        catch (TaskCanceledException)
        {
        }
    }
}
