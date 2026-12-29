using Rebalancer.Core.Logging;
using Rebalancer.ZooKeeper.ResourceManagement;
using Rebalancer.ZooKeeper.Zk;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.ZooKeeper.GlobalBarrier;

public class Follower : FollowerBase
{
    private int statusVersion;

    public Follower(
        IZooKeeperService zooKeeperService,
        IRebalancerLogger logger,
        ResourceManager store,
        string clientId,
        int clientNumber,
        string watchSiblingPath,
        TimeSpan sessionTimeout,
        TimeSpan onStartDelay,
        CancellationToken followerToken
    )
        : base(
            zooKeeperService,
            logger,
            store,
            clientId,
            clientNumber,
            watchSiblingPath,
            sessionTimeout,
            onStartDelay,
            followerToken,
            "status"
        )
    {
    }

    private protected override async Task WatchAssignmentAsync()
    {
        var status = await zooKeeperService.WatchStatusAsync(this);
        statusVersion = status.Version;
        if (status.RebalancingStatus == RebalancingStatus.StopActivity)
        {
            // PRB-0018: commanded before this watch was set, so no event follows; the coordinator may be waiting for
            // this client's confirmation
            RequestRebalancing();
        }
    }

    private protected override async Task RewatchAssignmentAsync() =>
        statusVersion = (await zooKeeperService.WatchStatusAsync(this)).Version;

    private protected override async Task<RebalancingResult> ProcessStatusChangeAsync(
        CancellationToken rebalancingToken
    )
    {
        var status = await zooKeeperService.WatchStatusAsync(this);
        if (status.Version != statusVersion)
        {
            logger.Warn(clientId, "Follower - The status has changed between the notification and response");
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        if (status.RebalancingStatus == RebalancingStatus.StopActivity)
        {
            logger.Info(clientId, "Follower - Status change received - stop activity");
            await store.InvokeOnStopActionsAsync(clientId, "Follower");

            if (rebalancingToken.IsCancellationRequested)
            {
                return RebalancingResult.Cancelled;
            }

            await zooKeeperService.SetFollowerAsStopped(clientId);
            logger.Info(clientId, "Follower - Created follower stopped node");
        }
        else if (status.RebalancingStatus == RebalancingStatus.ResourcesGranted)
        {
            logger.Info(clientId, "Follower - Status change received - resources granted");
            var resources = await zooKeeperService.GetResourcesAsync(null, null);

            var assignedResources = resources.ResourceAssignments.Assignments.Where(x => x.ClientId.Equals(clientId))
                .Select(x => x.Resource)
                .ToList();

            logger.Info(clientId, $"Follower - {assignedResources.Count} resources granted");

            if (store.IsInStartedState())
            {
                logger.Warn(
                    clientId,
                    "Follower - The resources granted status change has been received while already in the started state. Stopped all activity first"
                );
                await store.InvokeOnStopActionsAsync(clientId, "Follower");
            }

            if (onStartDelay.Ticks > 0)
            {
                logger.Info(clientId, $"Follower - Delaying on start for {(int)onStartDelay.TotalMilliseconds}ms");
                await WaitFor(onStartDelay, rebalancingToken);
            }

            if (rebalancingToken.IsCancellationRequested)
            {
                return RebalancingResult.Cancelled;
            }

            // PRB-0019: the stopped node goes before the handlers start. Left there, it would tell the coordinator of the
            // next rebalance that this client has stopped, while its handlers run
            await zooKeeperService.SetFollowerAsStarted(clientId);
            logger.Info(clientId, "Follower - Removed follower stopped node");

            // and that rebalance may have passed its barrier on the node just before it went. Then the status has changed,
            // and its watch, set above, brings the new one. An unchanged status means that the coordinator has yet to
            // command the stop, and will not find the node
            if ((await zooKeeperService.GetStatusAsync()).Version != status.Version)
            {
                logger.Info(clientId, "Follower - The grant is out of date, not starting");
                return RebalancingResult.Cancelled;
            }

            await store.InvokeOnStartActionsAsync(
                clientId,
                "Follower",
                assignedResources,
                rebalancingToken,
                followerToken
            );

            if (rebalancingToken.IsCancellationRequested)
            {
                return RebalancingResult.Cancelled;
            }
        }
        else if (status.RebalancingStatus == RebalancingStatus.StartConfirmed)
        {
            logger.Info(clientId, "Follower - All followers confirm started"); // no longer used
        }
        else
        {
            logger.Error(clientId, "Follower - Non-supported status received - ignoring");
        }

        return RebalancingResult.Complete;
    }
}
