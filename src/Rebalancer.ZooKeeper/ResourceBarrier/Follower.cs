using Rebalancer.Core.Logging;
using Rebalancer.ZooKeeper.ResourceManagement;
using Rebalancer.ZooKeeper.Zk;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.ZooKeeper.ResourceBarrier;

public class Follower : FollowerBase
{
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
            "resources"
        )
    {
    }

    private protected override Task WatchAssignmentAsync() => zooKeeperService.WatchResourcesDataAsync(this);

    private protected override async Task<RebalancingResult> ProcessStatusChangeAsync(
        CancellationToken rebalancingToken
    )
    {
        await store.InvokeOnStopActionsAsync(clientId, "Follower");

        var resources = await zooKeeperService.GetResourcesAsync(null, null);
        var assignedResources = resources.ResourceAssignments.Assignments.Where(x => x.ClientId.Equals(clientId))
            .Select(x => x.Resource)
            .ToList();

        if (onStartDelay.Ticks > 0)
        {
            logger.Info(clientId, $"Follower - Delaying on start for {(int)onStartDelay.TotalMilliseconds}ms");
            await WaitFor(onStartDelay, rebalancingToken);
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        await store.InvokeOnStartActionsAsync(clientId, "Follower", assignedResources, rebalancingToken, followerToken);

        return RebalancingResult.Complete;
    }
}
