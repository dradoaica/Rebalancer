using org.apache.zookeeper;
using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.ZooKeeper;
using Rebalancer.ZooKeeper.GlobalBarrier;
using Rebalancer.ZooKeeper.ResourceManagement;
using Rebalancer.ZooKeeper.Zk;
using System.Collections.Concurrent;
using System.Reflection;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     What a follower tells the coordinator in global-barrier mode, and when. PRB-0018: it confirms a stop commanded
///     before it watched the status. PRB-0019: it withdraws that confirmation before its handlers start. PRB-0020 and
///     PRB-0021: a lost connection stops its handlers at once, and a new role starts them again.
/// </summary>
public sealed class GlobalBarrierFollowerTests
{
    private const string ClientId = "c_0000000002";
    private const string SiblingPath = "/rebalancer/orders/clients/c_0000000001";

    [Theory]
    [InlineData(RebalancingStatus.StopActivity, true)]
    [InlineData(RebalancingStatus.ResourcesGranted, false)]
    public async Task ANewFollower_ConfirmsOnlyAStopThatIsAlreadyPending(RebalancingStatus status, bool confirms)
    {
        var group = Group(status);
        using var stop = new CancellationTokenSource();
        var follower = CreateFollower(group, new OnChangeActions(), stop.Token);

        await follower.BecomeFollowerAsync();
        var eventLoop = follower.StartEventLoopAsync();
        var confirmed = await Task.WhenAny(group.Stopped.Task, Task.Delay(TimeSpan.FromSeconds(5))) ==
                        group.Stopped.Task;
        await stop.CancelAsync();
        await eventLoop;

        Assert.Equal(confirms, confirmed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFollower_WithdrawsItsStop_ThenStartsOnlyIfTheGrantIsCurrent(bool nextRebalanceHasBegun)
    {
        var group = Group(RebalancingStatus.ResourcesGranted);
        group.AssignedTo = ClientId;
        group.CurrentVersion = nextRebalanceHasBegun ? 1 : 0;
        var actions = new OnChangeActions();
        actions.AddOnStartAction(_ => group.Calls.Enqueue("handlers started"));
        using var stop = new CancellationTokenSource();
        var follower = CreateFollower(group, actions, stop.Token);

        await follower.BecomeFollowerAsync();
        var eventLoop = follower.StartEventLoopAsync();
        await Task.Delay(TimeSpan.FromSeconds(3));
        await stop.CancelAsync();
        await eventLoop;

        string[] expected = nextRebalanceHasBegun ? ["stop withdrawn", "session closed",]
            : ["stop withdrawn", "handlers started", "session closed",];
        Assert.Equal(expected, group.Calls);
    }

    [Fact]
    public async Task AFollowerThatRefusedAnOldGrant_ConfirmsTheNextStop()
    {
        var group = Group(RebalancingStatus.ResourcesGranted);
        group.AssignedTo = ClientId;
        group.CurrentVersion = 1;
        using var stop = new CancellationTokenSource();
        var follower = CreateFollower(group, new OnChangeActions(), stop.Token);
        await follower.BecomeFollowerAsync();
        var eventLoop = follower.StartEventLoopAsync();
        await group.Withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(10));

        group.Status = RebalancingStatus.StopActivity;
        await follower.process(Event(Watcher.Event.EventType.NodeDataChanged, "/rebalancer/orders/status"));

        await group.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await stop.CancelAsync();
        await eventLoop;
    }

    // the ZooKeeper library delivers the next event only after process has returned, so a process that waits for a reply
    // on a connection that is gone never hears that it is gone
    [Theory]
    [InlineData(Watcher.Event.EventType.NodeDataChanged, "/rebalancer/orders/status")]
    [InlineData(Watcher.Event.EventType.NodeDeleted, SiblingPath)]
    public async Task AFollowerWaitingForAReply_StillHearsThatItIsDisconnected(
        Watcher.Event.EventType eventType,
        string path
    )
    {
        var group = Group(RebalancingStatus.ResourcesGranted);
        group.AssignedTo = ClientId;
        var started = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        var actions = new OnChangeActions();
        actions.AddOnStartAction(_ => started.TrySetResult());
        actions.AddOnStopAction(() =>
            {
                if (started.Task.IsCompleted)
                {
                    stopped.TrySetResult();
                }
            }
        );
        using var stop = new CancellationTokenSource();
        var follower = CreateFollower(group, actions, stop.Token);
        await follower.BecomeFollowerAsync();
        var eventLoop = follower.StartEventLoopAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        group.NoReply = true;
        await follower.process(Event(eventType, path)).WaitAsync(TimeSpan.FromSeconds(5));
        await follower.process(Event(Watcher.Event.EventType.None, null, Watcher.Event.KeeperState.Disconnected));

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stop.CancelAsync();
        await eventLoop;
    }

    // the old role was told of the disconnect, and nobody listens to it any more when the connection is back
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClientThatChangesRoleWhileDisconnected_StartsItsHandlers(bool becomesCoordinator)
    {
        var group = Group(RebalancingStatus.ResourcesGranted);
        group.AssignedTo = ClientId;
        var started = new TaskCompletionSource();
        var actions = new OnChangeActions();
        actions.AddOnStartAction(_ => started.TrySetResult());
        var store = Store(group, actions);
        store.Suspend(ClientId, "the old role");
        using var stop = new CancellationTokenSource();

        Task eventLoop;
        if (becomesCoordinator)
        {
            var coordinator = new Coordinator(
                // ReSharper disable once SuspiciousTypeConversion.Global
                (IZooKeeperService)group,
                new NullRebalancerLogger(),
                store,
                ClientId,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(10),
                TimeSpan.Zero,
                stop.Token
            );
            await coordinator.BecomeCoordinatorAsync(0);
            eventLoop = coordinator.StartEventLoopAsync();
        }
        else
        {
            var follower = CreateFollower(group, store, stop.Token);
            await follower.BecomeFollowerAsync();
            eventLoop = follower.StartEventLoopAsync();
        }

        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await stop.CancelAsync();
        await eventLoop;
    }

    // as for the coordinator: a stop handler that fails during a clean stop must not turn the stop into an abort
    [Fact]
    public async Task AFollowerWhoseStopHandlerFails_StillEndsAsCancelled()
    {
        var group = Group(RebalancingStatus.ResourcesGranted);
        group.AssignedTo = ClientId;
        var started = new TaskCompletionSource();
        var actions = new OnChangeActions();
        actions.AddOnStartAction(_ => started.TrySetResult());
        actions.AddOnStopAction(() => throw new InvalidOperationException("the handler failed"));
        using var stop = new CancellationTokenSource();
        var follower = CreateFollower(group, actions, stop.Token);
        await follower.BecomeFollowerAsync();
        var eventLoop = follower.StartEventLoopAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await stop.CancelAsync();

        Assert.Equal(FollowerExitReason.Cancelled, await eventLoop);
        Assert.Contains("session closed", group.Calls);
    }

    // the library creates its events itself, with a constructor that is not public
    private static WatchedEvent Event(
        Watcher.Event.EventType type,
        string? path,
        Watcher.Event.KeeperState state = Watcher.Event.KeeperState.SyncConnected
    ) =>
        (WatchedEvent)typeof(WatchedEvent)
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(x => x.GetParameters().Length == 3)
            .Invoke([type, state, path,]);

    private static GroupStatus Group(RebalancingStatus status)
    {
        // DispatchProxy creates that type at run time
        // ReSharper disable once SuspiciousTypeConversion.Global
        var group = (GroupStatus)DispatchProxy.Create<IZooKeeperService, GroupStatus>();
        group.Status = status;
        return group;
    }

    private static ResourceManager Store(GroupStatus group, OnChangeActions actions) =>
        // ReSharper disable once SuspiciousTypeConversion.Global
        new((IZooKeeperService)group, new NullRebalancerLogger(), actions, RebalancingMode.GlobalBarrier);

    private static Follower CreateFollower(GroupStatus group, OnChangeActions actions, CancellationToken token) =>
        CreateFollower(group, Store(group, actions), token);

    private static Follower CreateFollower(GroupStatus group, ResourceManager store, CancellationToken token) =>
        new(
            // ReSharper disable once SuspiciousTypeConversion.Global
            (IZooKeeperService)group,
            new NullRebalancerLogger(),
            store,
            ClientId,
            2,
            SiblingPath,
            TimeSpan.FromSeconds(10),
            TimeSpan.Zero,
            token
        );

    /// <summary>A group whose status is set and never changes, so no event tells the follower about it.</summary>
    public class GroupStatus : DispatchProxy
    {
        public RebalancingStatus Status { get; set; }
        public string? AssignedTo { get; set; }
        public int CurrentVersion { get; set; }
        public ConcurrentQueue<string> Calls { get; } = new();
        public TaskCompletionSource Stopped { get; } = new();
        public TaskCompletionSource Withdrawn { get; } = new();

        /// <summary>The connection is gone: what the watcher asks for is never answered.</summary>
        public bool NoReply { get; set; }

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IZooKeeperService.WatchStatusAsync) when NoReply:
                    return new TaskCompletionSource<StatusZnode>().Task;
                case nameof(IZooKeeperService.GetActiveClientsAsync) when NoReply:
                    return new TaskCompletionSource<ClientsZnode>().Task;
                case nameof(IZooKeeperService.GetActiveClientsAsync):
                    return Task.FromResult(
                        new ClientsZnode
                        {
                            ClientPaths = ["/rebalancer/orders/clients/" + ClientId,],
                        }
                    );
                case nameof(IZooKeeperService.GetStoppedAsync):
                    return Task.FromResult(new List<string>());
                case nameof(IZooKeeperService.WatchStatusAsync):
                    return Task.FromResult(
                        new StatusZnode
                        {
                            RebalancingStatus = Status,
                        }
                    );
                case nameof(IZooKeeperService.GetResourcesAsync):
                    return Task.FromResult(
                        new ResourcesZnode
                        {
                            ResourceAssignments = new ResourcesZnodeData
                            {
                                Assignments = AssignedTo == null ? [] :
                                [
                                    new ResourceAssignment
                                    {
                                        ClientId = AssignedTo,
                                        Resource = "r1",
                                    },
                                ],
                            },
                            Resources = ["r1",],
                        }
                    );
                case nameof(IZooKeeperService.GetStatusAsync):
                    return Task.FromResult(
                        new StatusZnode
                        {
                            RebalancingStatus = Status,
                            Version = CurrentVersion,
                        }
                    );
                case nameof(IZooKeeperService.CloseSessionAsync):
                    Calls.Enqueue("session closed");
                    return Task.CompletedTask;
                case nameof(IZooKeeperService.SetFollowerAsStarted):
                    Calls.Enqueue("stop withdrawn");
                    Withdrawn.TrySetResult();
                    return Task.CompletedTask;
                case nameof(IZooKeeperService.SetFollowerAsStopped):
                    Stopped.TrySetResult();
                    return Task.CompletedTask;
                default:
                    return targetMethod.ReturnType == typeof(Task<int>) ? Task.FromResult(0) : Task.CompletedTask;
            }
        }
    }
}
