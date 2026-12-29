using Rebalancer.Core.Logging;
using Rebalancer.ZooKeeper.ResourceManagement;
using Rebalancer.ZooKeeper.Zk;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.ZooKeeper.ResourceBarrier;

public class Coordinator : CoordinatorBase
{
    public Coordinator(
        IZooKeeperService zooKeeperService,
        IRebalancerLogger logger,
        ResourceManager store,
        string clientId,
        TimeSpan minimumRebalancingInterval,
        TimeSpan sessionTimeout,
        TimeSpan onStartDelay,
        CancellationToken coordinatorToken
    )
        : base(
            zooKeeperService,
            logger,
            store,
            clientId,
            minimumRebalancingInterval,
            sessionTimeout,
            onStartDelay,
            coordinatorToken
        )
    {
    }

    private protected override async Task<RebalancingResult> RebalanceAsync(CancellationToken rebalancingToken)
    {
        logger.Info(clientId, "Coordinator - Get clients and resources list");
        var clients = await zooKeeperService.GetActiveClientsAsync();
        var resources = await zooKeeperService.GetResourcesAsync(null, null);

        if (resources.Version != resourcesVersion)
        {
            throw new ZkStaleVersionException(
                "Resources znode version does not match expected value, indicates another client has been made coordinator and is executing a rebalancing."
            );
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        // if no resources were changed and there are more clients than resources then check
        // to see if rebalancing is necessary. If existing assignments are still valid then
        // a new client or the loss of a client with no assignments need not trigger a rebalancing
        if (!IsRebalancingRequired(clients, resources))
        {
            logger.Info(
                clientId,
                "Coordinator - No rebalancing required. No resource change. No change to existing clients. More clients than resources."
            );
            return RebalancingResult.Complete;
        }

        logger.Info(
            clientId,
            $"Coordinator - Assign resources ({string.Join(",", resources.Resources)}) to clients ({string.Join(",", clients.ClientPaths.Select(GetClientId))})"
        );
        var resourceAssignments = AssignRoundRobin(resources, clients);

        // write assignments back to resources znode
        resources.ResourceAssignments.Assignments = resourceAssignments;
        resourcesVersion = await zooKeeperService.SetResourcesAsync(resources);

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        await store.InvokeOnStopActionsAsync(clientId, "Coordinator");
        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        if (onStartDelay.Ticks > 0)
        {
            logger.Info(clientId, $"Coordinator - Delaying on start for {(int)onStartDelay.TotalMilliseconds}ms");
            await WaitFor(onStartDelay, rebalancingToken);
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        var leaderAssignments = resourceAssignments.Where(x => x.ClientId == clientId).Select(x => x.Resource).ToList();
        await store.InvokeOnStartActionsAsync(
            clientId,
            "Coordinator",
            leaderAssignments,
            rebalancingToken,
            coordinatorToken
        );
        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        return RebalancingResult.Complete;
    }
}
