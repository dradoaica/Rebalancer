using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Leases;
using Rebalancer.LeaseCoordination.Resources;
using Rebalancer.LeaseCoordination.Roles;
using Rebalancer.LeaseCoordination.Store;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.LeaseCoordination;

/// <summary>
///     The client loop of a lease-based backend (ADR-0029): leader election under a lease, the coordinator and
///     follower roles, recovery and clean stop. A backend provider builds its services and delegates to this class.
/// </summary>
internal sealed class LeaseCoordinatedProvider : IRebalancerProvider
{
    // the rebalancer.backend tag of the telemetry (ADR-0022), e.g. "sqlserver" or "redis"
    private readonly string backend;
    private readonly Guid clientId;
    private readonly IClientService clientService;
    private readonly Coordinator coordinator;
    private readonly Follower follower;
    private readonly ILeaseService leaseService;
    private readonly LocalActivity localActivity;
    private readonly IRebalancerLogger logger;

    // backend work after the start check and before the client record is created (resource group, client id)
    private readonly Func<string, string, Task>? onStarting;

    // guards this instance's started flag; one per provider, so providers in one process do not share it
    private readonly object startLockObj = new();
    private readonly ResourceGroupStore store;
    private volatile bool aborted;
    private ClientOptions currentClientOptions = new();
    private string currentResourceGroup = string.Empty;
    private volatile bool isCoordinator;

    // the token of the lease this node was granted, so a relinquish names it even if the role never ran
    private volatile int leaseFencingToken;
    private Task mainTask = Task.CompletedTask;
    private bool started;
    private volatile bool stopped;

    public LeaseCoordinatedProvider(
        string backend,
        IRebalancerLogger logger,
        ILeaseService leaseService,
        IResourceService resourceService,
        IClientService clientService,
        Func<string, string, Task>? onStarting = null
    )
    {
        this.backend = backend;
        this.logger = logger;
        this.leaseService = leaseService;
        this.clientService = clientService;
        this.onStarting = onStarting;
        store = new ResourceGroupStore();
        localActivity = new LocalActivity(store);
        clientId = Guid.NewGuid();
        coordinator = new Coordinator(backend, logger, resourceService, clientService, store);
        follower = new Follower(logger, clientService, store);
    }

    public async Task StartAsync(
        string resourceGroup,
        OnChangeActions onChangeActions,
        CancellationToken parentToken,
        ClientOptions clientOptions
    )
    {
        // just in case someone does some concurrency
        lock (startLockObj)
        {
            if (started)
            {
                throw new RebalancerException(
                    aborted ? "The client gave up after an error; create a new client to start again"
                        : "Context already started"
                );
            }

            started = true;
        }

        currentResourceGroup = resourceGroup;
        currentClientOptions = clientOptions;
        try
        {
            if (onStarting != null)
            {
                await onStarting(resourceGroup, clientId.ToString());
            }

            await clientService.CreateClientAsync(currentResourceGroup, clientId);
        }
        catch
        {
            lock (startLockObj)
            {
                started = false; // PRB-0016: nothing runs yet, so the host may try again
            }

            throw;
        }

#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        mainTask = Task.Run(async () =>
            {
                var resetPending = false;
                while (!parentToken.IsCancellationRequested)
                {
                    CancellationTokenSource childTaskCts = new();
                    try
                    {
                        // PRB-0015: a reset that failed (the store was still down) is repeated before the roles start;
                        // with its old record (Active, resources granted) this client would never be assigned again
                        if (resetPending)
                        {
                            await ResetRecordAsync();
                            resetPending = false;
                        }

                        BlockingCollection<ClientEvent> clientEvents = new();

                        var leaderElectionTask = StartLeadershipTask(childTaskCts.Token, clientEvents);
                        var roleTask = StartRoleTask(childTaskCts.Token, onChangeActions, clientEvents);

                        while (!parentToken.IsCancellationRequested &&
                               !leaderElectionTask.IsCompleted &&
                               !roleTask.IsCompleted &&
                               !clientEvents.IsCompleted &&
                               !IsContactLost())
                        {
                            await WaitFor(TimeSpan.FromMilliseconds(100), parentToken);
                        }

                        // cancel child tasks
                        childTaskCts.Cancel();

                        // PRB-0010: the role task ends before any handler is stopped below; still running, it could start
                        // the handlers after the error path stopped them, and they would keep running. Only the role
                        // task starts handlers, so the leadership task is not waited for here: its lease calls take no
                        // token and may run for a connect timeout, while no keep-alive is sent (awaited further down).
                        // ADR-0049: a role that hangs in a store call is not waited for once contact is lost; it can no
                        // longer run a handler then
                        while (!roleTask.IsCompleted && !IsContactLost())
                        {
                            await Task.WhenAny(roleTask, Task.Delay(TimeSpan.FromMilliseconds(100)));
                        }

                        var contactLost = IsContactLost();

                        if (parentToken.IsCancellationRequested)
                        {
                            logger.Info(clientId.ToString(), "Context shutting down due to cancellation");
                            // now, not after the leadership task, which may hang in a lease call (ADR-0049)
                            InvokeOnStopForCleanStop(onChangeActions);
                        }
                        else
                        {
                            if (leaderElectionTask.IsFaulted)
                            {
                                await NotifyOfErrorAsync(
                                    leaderElectionTask,
                                    $"Shutdown due to leader election task fault. Automatic restart is set to {clientOptions.AutoRecoveryOnError}",
                                    onChangeActions
                                );
                            }
                            else if (roleTask.IsFaulted)
                            {
                                await NotifyOfErrorAsync(
                                    roleTask,
                                    $"Shutdown due to coordinator/follower task fault. Automatic restart is set to {clientOptions.AutoRecoveryOnError}",
                                    onChangeActions
                                );
                            }
                            else if (contactLost)
                            {
                                NotifyOfError(
                                    onChangeActions,
                                    $"Shutdown because contact with the store was lost. Automatic restart is set to {clientOptions.AutoRecoveryOnError}",
                                    null
                                );
                            }
                            else
                            {
                                NotifyOfError(
                                    onChangeActions,
                                    $"Unknown shutdown reason. Automatic restart is set to {clientOptions.AutoRecoveryOnError}",
                                    null
                                );
                            }

                            if (clientOptions.AutoRecoveryOnError)
                            {
                                await WaitFor(clientOptions.RestartDelay, parentToken);
                            }
                            else
                            {
                                aborted = true; // gave up after an error: GetState reports Aborted (US-0021)
                                _ = WhenEndedAsync(leaderElectionTask, roleTask); // observes a later fault
                                break;
                            }
                        }

                        // ADR-0049: a call left behind may still write this client's record (e.g. Waiting), so both tasks end
                        // before the record is reset below, or it could land on the new registration (PRB-0012). Not
                        // covered: a write the driver gave up on that the network still delivers later. A task that
                        // fails only now is logged, not thrown: the record must be reset all the same (PRB-0015)
                        await WhenEndedAsync(leaderElectionTask, roleTask);
                        foreach (var fault in new[]
                                 {
                                     leaderElectionTask.Exception, roleTask.Exception,
                                 })
                        {
                            if (fault != null)
                            {
                                logger.Error(clientId.ToString(), "Ended with an error", fault);
                            }
                        }

                        if (contactLost)
                        {
                            localActivity.MarkPending();
                        }

                        store.Contact.Reset();

                        if (parentToken.IsCancellationRequested)
                        {
                            // clean stop: the handlers were stopped above, before the record goes, so the coordinator
                            // reassigns only resources nobody processes; this client id is never used again (ADR-0014)
                            await clientService.DeleteClientAsync(clientId);
                        }
                        else
                        {
                            resetPending = true;
                            await ResetRecordAsync();
                            resetPending = false;
                        }

                        if (isCoordinator)
                        {
                            await leaseService.RelinquishLeaseAsync(
                                new RelinquishLeaseRequest
                                {
                                    ClientId = clientId,
                                    FencingToken = leaseFencingToken,
                                    ResourceGroup = currentResourceGroup,
                                }
                            );
                        }
                    }
                    catch (Exception ex)
                    {
                        NotifyOfError(
                            onChangeActions,
                            $"An unexpected error has caused shutdown. Automatic restart is set to {clientOptions.AutoRecoveryOnError}",
                            ex
                        );

                        if (clientOptions.AutoRecoveryOnError)
                        {
                            await WaitFor(clientOptions.RestartDelay, parentToken);
                        }
                        else
                        {
                            aborted = true; // gave up after an error: GetState reports Aborted (US-0021)
                            break;
                        }
                    }
                }

                // PRB-0006: the loop ended on cancellation (StopAsync), not because the client gave up
                if (parentToken.IsCancellationRequested && !aborted)
                {
                    stopped = true;
                }
            }
        );
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
    }

    public async Task RecreateClientAsync()
    {
        if (!started)
        {
            throw new RebalancerException("Context not started");
        }

        await clientService.CreateClientAsync(currentResourceGroup, clientId);
    }

    public async Task WaitForCompletionAsync()
    {
        try
        {
            await mainTask;
        }
        catch (Exception ex)
        {
            logger.Error(clientId.ToString(), ex);
        }
    }

    /// <summary>
    ///     Returns at once (ADR 0007): while assignment is pending the state is PendingAssignment and no resources are
    ///     returned. To wait for an assignment, the client has <c>WaitForAssignmentAsync</c> (ADR-0038).
    /// </summary>
    public AssignedResources GetAssignedResources()
    {
        if (aborted || stopped)
        {
            return new AssignedResources
            {
                Resources = new List<string>(),
                ClientState = aborted ? ClientState.Aborted : ClientState.Stopped,
            };
        }

        var response = store.GetResources();
        return new AssignedResources
        {
            Resources = response.Resources,
            ClientState = GetState(response.AssignmentStatus),
        };
    }

    public ClientState GetState()
    {
        if (aborted)
        {
            return ClientState.Aborted;
        }

        if (stopped)
        {
            return ClientState.Stopped;
        }

        if (started)
        {
            var response = store.GetResources();
            return GetState(response.AssignmentStatus);
        }

        return ClientState.NotStarted;
    }

    private async Task NotifyOfErrorAsync(Task faultedTask, string message, OnChangeActions onChangeActions)
    {
        await InvokeOnErrorAsync(faultedTask, message, onChangeActions);
        InvokeOnStop(onChangeActions);
    }

    private void NotifyOfError(OnChangeActions onChangeActions, string message, Exception? exception)
    {
        InvokeOnError(onChangeActions, message, exception);
        InvokeOnStop(onChangeActions);
    }

    private async Task InvokeOnErrorAsync(Task faultedTask, string message, OnChangeActions onChangeActions)
    {
        try
        {
            await faultedTask;
        }
        catch (Exception ex)
        {
            InvokeOnError(onChangeActions, message, ex);
        }
    }

    private void InvokeOnError(OnChangeActions onChangeActions, string message, Exception? exception)
    {
        try
        {
            foreach (var onAbortActions in onChangeActions.OnAbortActions)
            {
                onAbortActions.Invoke(message, exception);
            }
        }
        catch (Exception ex)
        {
            logger.Error(clientId.ToString(), ex.ToString());
        }
    }

    // StopAsync raises OnUnassignment, as documented and as ZooKeeper does; only if the handlers were started
    private void InvokeOnStopForCleanStop(OnChangeActions onChangeActions)
    {
        if (!localActivity.IsAssigned)
        {
            return;
        }

        try
        {
            localActivity.InvokeStopHandlers(onChangeActions);
        }
        catch (Exception ex)
        {
            logger.Error(clientId.ToString(), ex.ToString());
        }

        localActivity.MarkPending();
    }

    private void InvokeOnStop(OnChangeActions onChangeActions)
    {
        coordinator.SetStoppedDueToInternalErrorFlag();
        coordinator.CancelPendingStart();
        follower.CancelPendingStart();
        try
        {
            localActivity.InvokeStopHandlers(onChangeActions);
        }
        catch (Exception ex)
        {
            logger.Error(clientId.ToString(), ex.ToString());
        }

        // PRB-0005: the handlers are stopped, so the client no longer reports its old assignment
        localActivity.MarkPending();
    }

    // For a restart after an error (PRB-0005): the record is reused as a new registration would write it, so a
    // coordinator includes this client again. With a custom client service it is reused (Terminated -> Waiting) only if
    // this client becomes the coordinator.
    private Task ResetRecordAsync() =>
        clientService is IFencedClientService fenced ? fenced.ResetClientAsync(clientId)
            : clientService.SetClientStatusAsync(clientId, ClientStatus.Terminated);

    // ADR-0049: only a node with an assignment has handlers to stop
    private bool IsContactLost() => localActivity.IsAssigned && store.Contact.TryDeclareLost();

    // waits for the tasks without throwing: their faults are read (and reported) by the caller
    private static async Task WhenEndedAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception)
        {
            // observed through each task's IsFaulted / Exception
        }
    }

    // ADR-0044: a lease service answers Granted and Denied with the lease; one that does not is a bug in that service
    private static Lease LeaseOf(LeaseResponse response) =>
        response.Lease ??
        throw new RebalancerException($"The lease service answered {response.Result} without a lease");

    private Task StartLeadershipTask(CancellationToken token, BlockingCollection<ClientEvent> clientEvents) =>
        Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        AcquireLeaseRequest request = new()
                        {
                            ClientId = clientId,
                            ResourceGroup = currentResourceGroup,
                        };
                        var response = await WithRetriesAsync(() => leaseService.TryAcquireLeaseAsync(request), token);
                        if (response.Result == LeaseResult.Granted) // is now the Coordinator
                        {
                            RebalancerTelemetry.RecordElection(backend, currentResourceGroup);
                            await ExecuteLeaseRenewals(token, clientEvents, LeaseOf(response));
                        }
                        else if (response.Result == LeaseResult.Denied) // is a Follower
                        {
                            var lease = LeaseOf(response);
                            PostFollowerEvent(lease, clientEvents);
                            await WaitFor(GetInterval(lease.HeartbeatPeriod), token);
                        }
                        else if (response.Result == LeaseResult.NoLease)
                        {
                            throw new RebalancerException($"The resource group {currentResourceGroup} does not exist.");
                        }
                        else if (response.IsErrorResponse())
                        {
                            throw new RebalancerException("An non-recoverable error occurred.", response.Exception);
                        }
                        else
                        {
                            throw new RebalancerException(
                                "A non-supported lease result was received"
                            ); // should never happen, just in case I screw up in the future
                        }
                    }
                }
                finally
                {
                    clientEvents.CompleteAdding();
                }
            }
        );

    private async Task ExecuteLeaseRenewals(
        CancellationToken token,
        BlockingCollection<ClientEvent> clientEvents,
        Lease lease
    )
    {
        CoordinatorToken coordinatorToken = new();
        leaseFencingToken = lease.FencingToken;
        PostLeaderEvent(lease, coordinatorToken, clientEvents);
        await WaitFor(GetInterval(lease.HeartbeatPeriod), token, coordinatorToken);

        // lease renewal loop
        while (!token.IsCancellationRequested && !coordinatorToken.FencingTokenViolation)
        {
            RenewLeaseRequest request = new()
            {
                ClientId = clientId,
                ResourceGroup = currentResourceGroup,
                FencingToken = lease.FencingToken,
            };
            var response = await WithRetriesAsync(() => leaseService.TryRenewLeaseAsync(request), token);
            if (response.Result == LeaseResult.Granted)
            {
                PostLeaderEvent(lease, coordinatorToken, clientEvents);
                await WaitFor(GetInterval(lease.HeartbeatPeriod), token, coordinatorToken);
            }
            else if (response.Result == LeaseResult.Denied)
            {
                PostFollowerEvent(lease, clientEvents);
                await WaitFor(GetInterval(lease.HeartbeatPeriod), token);
                break;
            }
            else if (response.Result == LeaseResult.NoLease)
            {
                throw new RebalancerException($"The resource group {currentResourceGroup} does not exist.");
            }
            else if (response.IsErrorResponse())
            {
                throw new RebalancerException("An non-recoverable error occurred.", response.Exception);
            }
            else
            {
                throw new RebalancerException(
                    "A non-supported lease result was received"
                ); // should never happen, just in case I screw up in the future
            }
        }
    }

    // up to three tries, waiting 2s and then 4s between them
    private async Task<LeaseResponse> WithRetriesAsync(Func<Task<LeaseResponse>> request, CancellationToken token)
    {
        var delaySeconds = 2;
        var response = await request();
        for (var retriesLeft = 2; retriesLeft > 0 && response.Result == LeaseResult.TransientError; retriesLeft--)
        {
            await WaitFor(TimeSpan.FromSeconds(delaySeconds), token);
            delaySeconds *= 2;
            response = await request();
        }

        return response;
    }

    private TimeSpan GetInterval(TimeSpan heartbeatPeriod) =>
        TimeSpan.FromMilliseconds(heartbeatPeriod.TotalMilliseconds / 2.5);

    private void PostLeaderEvent(
        Lease lease,
        CoordinatorToken coordinatorToken,
        BlockingCollection<ClientEvent> clientEvents
    )
    {
        var fencingToken = lease.FencingToken;
        var keepAliveExpiryPeriod = lease.ExpiryPeriod;
        logger.Debug(clientId.ToString(), $"{clientId} is leader");
        isCoordinator = true;
        ClientEvent clientEvent = new()
        {
            ResourceGroup = currentResourceGroup,
            EventType = EventType.Coordinator,
            FencingToken = fencingToken,
            CoordinatorToken = coordinatorToken,
            KeepAliveExpiryPeriod = keepAliveExpiryPeriod,
            ClientRecordRetention = ClientOptions.GetClientRecordRetention(currentClientOptions, keepAliveExpiryPeriod),
            OnAssignmentDelay = currentClientOptions.OnAssignmentDelay,
            TickInterval = GetInterval(lease.HeartbeatPeriod),
        };
        clientEvents.Add(clientEvent);
    }

    private void PostFollowerEvent(Lease lease, BlockingCollection<ClientEvent> clientEvents)
    {
        var keepAliveExpiryPeriod = lease.ExpiryPeriod;
        logger.Debug(clientId.ToString(), $"{clientId} is follower");
        isCoordinator = false;
        ClientEvent clientEvent = new()
        {
            EventType = EventType.Follower,
            ResourceGroup = currentResourceGroup,
            KeepAliveExpiryPeriod = keepAliveExpiryPeriod,
            OnAssignmentDelay = currentClientOptions.OnAssignmentDelay,
            TickInterval = GetInterval(lease.HeartbeatPeriod),
        };
        clientEvents.Add(clientEvent);
    }

    // OnAssignmentDelay is applied by the roles, between a grant and its start actions (PRB-0007)
    private Task StartRoleTask(
        CancellationToken token,
        OnChangeActions onChangeActions,
        BlockingCollection<ClientEvent> clientEvents
    ) => Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && !clientEvents.IsAddingCompleted)
            {
                // take the most recent event, if multiple are queued up then we only need the latest
                ClientEvent? clientEvent = null;
                while (clientEvents.TryTake(out var queuedEvent))
                {
                    clientEvent = queuedEvent;
                }

                // if there was an event then call the appropriate role beahvaiour
                if (clientEvent != null)
                {
                    if (clientEvent.EventType == EventType.Coordinator)
                    {
                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        follower.CancelPendingStart();

                        await coordinator.ExecuteCoordinatorRoleAsync(clientId, clientEvent, onChangeActions, token);
                    }
                    else
                    {
                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        coordinator.CancelPendingStart();

                        await follower.ExecuteFollowerRoleAsync(clientId, clientEvent, onChangeActions, token);
                    }
                }
                else
                {
                    // short, so a keep-alive is not late by it (ADR-0049); it was 1 s before 7.1
                    await WaitFor(TimeSpan.FromMilliseconds(100), token);
                }
            }
        }
    );

    private async Task WaitFor(TimeSpan delayPeriod, CancellationToken token, CoordinatorToken coordinatorToken)
    {
        Stopwatch sw = new();
        sw.Start();
        while (!token.IsCancellationRequested && !coordinatorToken.FencingTokenViolation)
        {
            if (sw.Elapsed < delayPeriod)
            {
                await WaitFor(TimeSpan.FromMilliseconds(100), token);
            }
            else
            {
                break;
            }
        }
    }

    private async Task WaitFor(TimeSpan delayPeriod, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayPeriod, token);
        }
        catch (TaskCanceledException)
        {
        }
    }

    private ClientState GetState(AssignmentStatus assignmentState)
    {
        switch (assignmentState)
        {
            case AssignmentStatus.ResourcesAssigned:
            case AssignmentStatus.NoResourcesAssigned:
                return ClientState.Assigned;
            case AssignmentStatus.AssignmentInProgress:
            default:
                return ClientState.PendingAssignment;
        }
    }
}
