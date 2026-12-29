using Rebalancer.Core;
using Rebalancer.LeaseCoordination.Clients;
using Xunit;

namespace Rebalancer.IntegrationTests;

/// <summary>
///     Backend-independent scenarios for a SQL Server, PostgreSQL or Redis node that stops responding longer than the
///     lease / keep-alive expiry and then resumes, or whose store call fails once. The group must hold exactly
///     <see cref="Resources" /> with a short lease expiry. Besides what the nodes report, the multi-node scenarios check
///     what they process with a <see cref="ProcessingMonitor" /> (US-0024 follow-up).
/// </summary>
internal static class PausedNodeScenarios
{
    public static readonly string[] Resources = ["r1", "r2",];

    // after resuming, a node stops at its first follower tick (heartbeat / 2.5); the margin absorbs slow CI hosts
    private static readonly TimeSpan ReleaseAfterResume = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SafetyWindow = TimeSpan.FromSeconds(15);

    private static readonly ClientOptions Options = new()
    {
        AutoRecoveryOnError = true,
        RestartDelay = TimeSpan.FromSeconds(1),
    };

    /// <summary>
    ///     PRB-0003 / ADR-0019: the coordinator reassigns the resource of a follower paused past the keep-alive expiry
    ///     and records "stop" for it. The follower itself stopped its handlers before that (ADR-0049).
    /// </summary>
    public static async Task FollowerPausedPastExpiry_StopsBeforeItResumes(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        var pause = new NodePause();
        using var coordinator = new RebalancerClient(createProvider());
        using var follower = new RebalancerClient(createPausableProvider(pause));
        var followerStops = new StopRecorder(follower, pause);
        var monitor = Monitor((coordinator, "coordinator", null), (follower, "follower", pause));
        try
        {
            await coordinator.StartAsync(group, Options);
            await WaitUntilAsync(() => Holds(coordinator, Resources), "the first node never held both resources");
            await follower.StartAsync(group, Options);
            await WaitUntilAsync(
                () => Held(follower).Count == 1 && Held(coordinator).Count == 1,
                "the resources were never split between the two nodes"
            );

            pause.Pause();
            await WaitUntilAsync(
                () => Holds(coordinator, Resources),
                "the coordinator never reassigned the paused follower's resource"
            );
            // what a frozen process would read at its first tick; read here because this node resets its record itself
            // when it resumes (ADR-0049)
            Assert.Equal(CoordinatorStatus.StopActivity, (await pause.ReadRecordAsync!()).CoordinatorStatus);
            pause.Resume();

            await WaitUntilAsync(
                () => !Overlaps(coordinator, follower),
                "the resumed follower kept the reassigned resource",
                ReleaseAfterResume
            );
            Assert.True(
                followerStops.StoppedWhilePaused,
                "the follower kept its handlers without its store (ADR-0049)"
            );

            await AssertNeverBothHoldAResourceAsync(coordinator, follower, monitor);
        }
        finally
        {
            pause.Resume();
            await coordinator.StopAsync(TimeSpan.FromSeconds(30));
            await follower.StopAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    ///     PRB-0001: a coordinator stalled past its lease expiry loses the lease; the successor takes all resources, and
    ///     the demoted node has given up its own before it resumes (ADR-0049).
    /// </summary>
    public static async Task CoordinatorStalledPastLeaseExpiry_GivesUpItsResourcesAfterResume(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        var pause = new NodePause();
        using var stalled = new RebalancerClient(createPausableProvider(pause));
        using var successor = new RebalancerClient(createProvider());
        var stalledStops = new StopRecorder(stalled, pause);
        var monitor = Monitor((stalled, "stalled", pause), (successor, "successor", null));
        try
        {
            await stalled.StartAsync(group, Options);
            await WaitUntilAsync(() => Holds(stalled, Resources), "the first node never held both resources");
            await successor.StartAsync(group, Options);
            await WaitUntilAsync(
                () => Held(stalled).Count == 1 && Held(successor).Count == 1,
                "the resources were never split between the two nodes"
            );

            pause.Pause();
            await WaitUntilAsync(
                () => Holds(successor, Resources),
                "the successor never took over the stalled coordinator's resources"
            );
            pause.Resume();

            await WaitUntilAsync(
                () => !Overlaps(stalled, successor),
                "the demoted coordinator kept its resource",
                ReleaseAfterResume
            );
            Assert.True(
                stalledStops.StoppedWhilePaused,
                "the coordinator kept its handlers without its store (ADR-0049)"
            );

            await AssertNeverBothHoldAResourceAsync(stalled, successor, monitor);
        }
        finally
        {
            pause.Resume();
            await stalled.StopAsync(TimeSpan.FromSeconds(30));
            await successor.StopAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    ///     PRB-0005: a follower whose keep-alive fails recovers (auto-recovery) and is assigned again; its record must
    ///     not stay Terminated, which no coordinator includes.
    /// </summary>
    public static async Task FollowerRecoversFromAStoreError_IsAssignedAgain(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        var faults = new NodePause();
        using var coordinator = new RebalancerClient(createProvider());
        using var follower = new RebalancerClient(createPausableProvider(faults));
        var monitor = Monitor((coordinator, "coordinator", null), (follower, "follower", null));
        var aborted = 0;
        var assignedAfterAbort = 0;
        follower.OnAborted += (_, _) => Interlocked.Exchange(ref aborted, 1);
        follower.OnAssignment += (_, _) =>
        {
            if (Volatile.Read(ref aborted) == 1)
            {
                Interlocked.Exchange(ref assignedAfterAbort, 1);
            }
        };
        try
        {
            await coordinator.StartAsync(group, Options);
            await WaitUntilAsync(() => Holds(coordinator, Resources), "the first node never held both resources");
            await follower.StartAsync(group, Options);
            await WaitUntilAsync(
                () => Held(follower).Count == 1 && Held(coordinator).Count == 1,
                "the resources were never split between the two nodes"
            );

            faults.FailNextKeepAlive();
            await WaitUntilAsync(
                () => Volatile.Read(ref aborted) == 1,
                "the injected store error never reached the follower"
            );
            await WaitUntilAsync(
                () => Volatile.Read(ref assignedAfterAbort) == 1 &&
                      Held(follower).Count == 1 &&
                      Held(coordinator).Count == 1,
                "the follower was not assigned again after recovering from the error (PRB-0005)"
            );

            await AssertNeverBothHoldAResourceAsync(coordinator, follower, monitor);
        }
        finally
        {
            await coordinator.StopAsync(TimeSpan.FromSeconds(30));
            await follower.StopAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    ///     StopAsync raises OnUnassignment before it returns, as documented: a host that stops its handlers there does
    ///     not keep processing resources the group gives to another node.
    /// </summary>
    public static async Task ACleanStop_RaisesOnUnassignmentBeforeItReturns(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        using var client = new RebalancerClient(createProvider());
        var unassigned = 0;
        // ReSharper disable once AccessToModifiedClosure
        client.OnUnassignment += (_, _) => Interlocked.Increment(ref unassigned);
        await client.StartAsync(group, Options);
        await WaitUntilAsync(() => Holds(client, Resources), "the node never held both resources");
        var before = Volatile.Read(ref unassigned);

        await client.StopAsync(TimeSpan.FromSeconds(30));

        Assert.True(Volatile.Read(ref unassigned) > before, "StopAsync returned without raising OnUnassignment");
        Assert.Empty(Held(client));
    }

    /// <summary>
    ///     ADR-0026: a coordinator that stalls at its stop barrier (right after recording stop for the new node) until
    ///     its lease expired. The successor takes every resource; the resumed node stops its handlers and never grants or
    ///     starts anything under its old lease.
    /// </summary>
    public static async Task CoordinatorStalledAtTheBarrier_StartsNothingAfterResume(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        var pause = new NodePause();
        using var stalled = new RebalancerClient(createPausableProvider(pause));
        using var successor = new RebalancerClient(createProvider());
        var stalledStops = new StopRecorder(stalled, pause);
        var monitor = Monitor((stalled, "stalled", pause), (successor, "successor", null));
        try
        {
            await stalled.StartAsync(group, Options);
            await WaitUntilAsync(() => Holds(stalled, Resources), "the first node never held both resources");

            pause.PauseAfterNext("StopActivityAsync");
            await successor.StartAsync(group, Options);
            await WaitUntilAsync(
                () => Holds(successor, Resources),
                "the successor never took over from the coordinator stalled at its barrier"
            );
            pause.Resume();

            await WaitUntilAsync(
                () => stalledStops.StoppedWhilePaused && !monitor.ProcessedBy("stalled").Any(),
                "the coordinator stalled at its barrier did not stop its handlers",
                ReleaseAfterResume
            );
            await AssertNeverBothHoldAResourceAsync(stalled, successor, monitor);
        }
        finally
        {
            pause.Resume();
            await stalled.StopAsync(TimeSpan.FromSeconds(30));
            await successor.StopAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    ///     ADR-0026: a coordinator that stalls right after granting, before it started its own share, until its lease
    ///     expired. The successor takes every resource. The stalled node gives its grant up while it has no contact with the
    ///     store (ADR-0049), so it does not start that share when it resumes.
    /// </summary>
    public static async Task CoordinatorStalledAfterGranting_StartsNothingAfterResume(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        var pause = new NodePause();
        using var stalled = new RebalancerClient(createPausableProvider(pause));
        using var successor = new RebalancerClient(createProvider());
        var stalledStops = new StopRecorder(stalled, pause);
        var monitor = Monitor((stalled, "stalled", pause), (successor, "successor", null));
        try
        {
            await stalled.StartAsync(group, Options);
            await WaitUntilAsync(() => Holds(stalled, Resources), "the first node never held both resources");

            pause.PauseAfterNext("StartActivityAsync");
            await successor.StartAsync(group, Options);
            await WaitUntilAsync(
                () => Holds(successor, Resources),
                "the successor never took over from the coordinator stalled after granting"
            );
            pause.Resume();

            await WaitUntilAsync(
                () => stalledStops.StoppedWhilePaused &&
                      !monitor.ProcessedBy("stalled").Intersect(monitor.ProcessedBy("successor")).Any(),
                "the coordinator resumed after granting kept processing the successor's resources",
                ReleaseAfterResume
            );
            await AssertNeverBothHoldAResourceAsync(stalled, successor, monitor);
        }
        finally
        {
            pause.Resume();
            await stalled.StopAsync(TimeSpan.FromSeconds(30));
            await successor.StopAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    ///     PRB-0006: a client stopped with StopAsync reports Stopped, as documented, so BlockAsync returns and the health
    ///     check (ADR-0023) reports it Unhealthy.
    /// </summary>
    public static async Task AStoppedClient_ReportsStopped(
        string group,
        Func<IRebalancerProvider> createProvider,
        Func<NodePause, IRebalancerProvider> createPausableProvider
    )
    {
        using var client = new RebalancerClient(createProvider());
        await client.StartAsync(group, Options);
        await WaitUntilAsync(() => Holds(client, Resources), "the node never held both resources");

        await client.StopAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ClientState.Stopped, client.GetCurrentState());
        Assert.Equal(ClientState.Stopped, client.GetAssignedResources().ClientState);
    }

    private static IList<string> Held(RebalancerClient client) => client.GetAssignedResources().Resources;

    private static bool Holds(RebalancerClient client, IEnumerable<string> resources) =>
        resources.All(Held(client).Contains);

    private static bool Overlaps(RebalancerClient a, RebalancerClient b) => Held(a).Intersect(Held(b)).Any();

    private static async Task WaitUntilAsync(Func<bool> condition, string failure, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? Settle);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(100);
        }
    }

    // once both nodes run normally again, the usual invariant holds: no resource on two nodes at the same observation;
    // with a monitor, also none processed by two nodes at once, now or earlier in the scenario
    private static async Task AssertNeverBothHoldAResourceAsync(
        RebalancerClient a,
        RebalancerClient b,
        ProcessingMonitor? monitor = null
    )
    {
        var deadline = DateTime.UtcNow + SafetyWindow;
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(Overlaps(a, b), "Invariant violated: both nodes hold the same resource.");
            await Task.Delay(100);
        }

        if (monitor != null)
        {
            monitor.CheckWindows();
            Assert.True(monitor.Overlaps.Count == 0, string.Join(Environment.NewLine, monitor.Overlaps));
        }
    }

    // US-0024 follow-up: what the nodes process; a node's pauses open the ADR-0019 window of ReleaseAfterResume
    private static ProcessingMonitor Monitor(params (RebalancerClient Client, string Name, NodePause? Pause)[] nodes)
    {
        var monitor = new ProcessingMonitor();
        foreach (var (client, name, pause) in nodes)
        {
            monitor.Attach(client, name);
            if (pause != null)
            {
                pause.Paused += () => monitor.Pause(name);
                pause.Resumed += () => monitor.Resume(name, ReleaseAfterResume);
            }
        }

        return monitor;
    }

    // ADR-0049: whether the node's stop handlers ran between its pause and its resume
    private sealed class StopRecorder
    {
        private volatile bool paused;
        private volatile bool stoppedWhilePaused;

        public StopRecorder(RebalancerClient client, NodePause pause)
        {
            pause.Paused += () => paused = true;
            client.OnUnassignment += (_, _) =>
            {
                if (paused && !pause.HasResumed)
                {
                    stoppedWhilePaused = true;
                }
            };
        }

        public bool StoppedWhilePaused => stoppedWhilePaused;
    }
}
