using Rebalancer.Core.Logging;
using Rebalancer.ZooKeeper.ResourceManagement;
using Rebalancer.ZooKeeper.Zk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.ZooKeeper.GlobalBarrier;

public class Coordinator : CoordinatorBase
{
    private StatusZnode status = new();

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

    private protected override async Task ReadGroupStateAsync() => status = await zooKeeperService.GetStatusAsync();

    private protected override async Task<RebalancingResult> RebalanceAsync(CancellationToken rebalancingToken)
    {
        // the clients and resources identified in the stop phase are the only
        // ones taken into account during the rebalancing

        var stopPhaseResult = await StopActivityPhaseAsync(rebalancingToken);
        if (stopPhaseResult.PhaseResult != RebalancingResult.Complete)
        {
            return stopPhaseResult.PhaseResult;
        }

        var assignPhaseResult = await AssignResourcesPhaseAsync(
            rebalancingToken,
            stopPhaseResult.ResourcesZnode,
            stopPhaseResult.ClientsZnode
        );
        if (assignPhaseResult != RebalancingResult.Complete)
        {
            return assignPhaseResult;
        }

        var verifyPhaseResult = await VerifyStartedPhaseAsync(rebalancingToken, stopPhaseResult.FollowerIds);
        if (verifyPhaseResult != RebalancingResult.Complete)
        {
            return verifyPhaseResult;
        }

        return RebalancingResult.Complete;
    }

    private async Task<StopPhaseResult> StopActivityPhaseAsync(CancellationToken rebalancingToken)
    {
        logger.Info(clientId, "Coordinator - Get active clients and resources");
        var clients = await zooKeeperService.GetActiveClientsAsync();
        var followerIds = clients.ClientPaths.Select(GetClientId).Where(x => x != clientId).ToList();
        var resources = await zooKeeperService.GetResourcesAsync(null, null);
        logger.Info(
            clientId,
            $"Coordinator - {followerIds.Count} followers in scope and {resources.Resources.Count} resources in scope"
        );
        logger.Info(
            clientId,
            $"Coordinator - Assign resources ({string.Join(",", resources.Resources)}) to clients ({string.Join(",", clients.ClientPaths.Select(GetClientId))})"
        );

        if (resources.Version != resourcesVersion)
        {
            throw new ZkStaleVersionException(
                "Resources znode version does not match expected value, indicates another client has been made coordinator and is executing a rebalancing."
            );
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return new StopPhaseResult(RebalancingResult.Cancelled);
        }

        // if no resources were changed and there are more clients than resources then check
        // to see if rebalancing is necessary. If existing assignments are still valid then
        // a new client or the loss of a client with no assignments need not trigger a rebalancing
        if (!IsRebalancingRequired(clients, resources))
        {
            logger.Info(
                clientId,
                "Coordinator - No rebalancing required. No resource change. No change to existing assigned clients. More clients than resources."
            );
            return new StopPhaseResult(RebalancingResult.NotRequired);
        }

        logger.Info(clientId, "Coordinator - Command followers to stop");
        status.RebalancingStatus = RebalancingStatus.StopActivity;
        status.Version = await zooKeeperService.SetStatus(status);

        if (rebalancingToken.IsCancellationRequested)
        {
            return new StopPhaseResult(RebalancingResult.Cancelled);
        }

        await store.InvokeOnStopActionsAsync(clientId, "Coordinator");

        // wait for confirmation that all followers have stopped or for time limit
        while (!rebalancingToken.IsCancellationRequested)
        {
            var stopped = await zooKeeperService.GetStoppedAsync();

            if (AreClientsStopped(followerIds, stopped))
            {
                logger.Info(clientId, $"Coordinator - All {stopped.Count} in scope followers have stopped");
                break;
            }

            // check that a client hasn't died mid-rebalancing, if so, trigger a new rebalancing and abort this one.
            // else wait and check again
            var latestClients = await zooKeeperService.GetActiveClientsAsync();
            var missingClients = GetMissing(followerIds, latestClients.ClientPaths);
            if (missingClients.Any())
            {
                logger.Info(
                    clientId,
                    $"Coordinator - {missingClients.Count} followers have disappeared. Missing: {string.Join(",", missingClients)}. Triggering new rebalancing."
                );
                RequestRebalancing();
                return new StopPhaseResult(RebalancingResult.Cancelled);
            }

            var pendingClientIds = GetMissing(followerIds, stopped);
            logger.Info(clientId, $"Coordinator - waiting for followers to stop: {string.Join(",", pendingClientIds)}");
            await WaitFor(TimeSpan.FromSeconds(2), rebalancingToken); // try again in 2s
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return new StopPhaseResult(RebalancingResult.Cancelled);
        }

        StopPhaseResult phaseResult = new(RebalancingResult.Complete)
        {
            ResourcesZnode = resources,
            ClientsZnode = clients,
            FollowerIds = followerIds,
        };

        return phaseResult;
    }

    private async Task<RebalancingResult> AssignResourcesPhaseAsync(
        CancellationToken rebalancingToken,
        ResourcesZnode resources,
        ClientsZnode clients
    )
    {
        logger.Info(clientId, "Coordinator - Assign resources to clients");
        var resourceAssignments = AssignRoundRobin(resources, clients);

        // write assignments back to resources znode
        resources.ResourceAssignments.Assignments = resourceAssignments;
        resourcesVersion = await zooKeeperService.SetResourcesAsync(resources);

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        status.RebalancingStatus = RebalancingStatus.ResourcesGranted;
        status.Version = await zooKeeperService.SetStatus(status);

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

    private async Task<RebalancingResult> VerifyStartedPhaseAsync(
        CancellationToken rebalancingToken,
        IList<string> followerIds
    )
    {
        logger.Info(clientId, "Coordinator - Verify all followers have accepted their resources");
        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        while (!rebalancingToken.IsCancellationRequested)
        {
            var stopped = await zooKeeperService.GetStoppedAsync();
            var stoppedClientsInScope = GetPresentInBoth(followerIds, stopped);
            if (!stoppedClientsInScope.Any())
            {
                break;
            }

            logger.Info(
                clientId,
                $"Coordinator - Waiting for {stoppedClientsInScope.Count} remaining in scope followers to accept their resources"
            );
            await WaitFor(TimeSpan.FromSeconds(2), rebalancingToken); // try again in 2s
        }

        if (rebalancingToken.IsCancellationRequested)
        {
            return RebalancingResult.Cancelled;
        }

        logger.Info(clientId, "Coordinator - All followers have accepted their resources");
        //status.RebalancingStatus = RebalancingStatus.StartConfirmed;
        //this.status.Version = await this.zooKeeperService.SetStatus(status);

        return RebalancingResult.Complete;
    }

    private bool AreClientsStopped(List<string> followerIds, List<string> stoppedPaths)
    {
        var stoppedClientIds = stoppedPaths.Select(x => GetClientId(x)).ToList();

        // we only care that the clients that fall under the current rebalancing are included in the list of stopped nodes
        // it is possible that since rebalancing started, a new client came online and saw the status change to stop activity
        // and added its own stopped node. These we ignore.
        return followerIds.Intersect(stoppedClientIds).Count() == followerIds.Count;
    }

    private List<string> GetMissing(List<string> followerIds, List<string> clientPaths2)
    {
        var clientIds2 = clientPaths2.Select(x => GetClientId(x)).OrderBy(x => x, StringComparer.Ordinal).ToList();

        return followerIds.Except(clientIds2).ToList();
    }

    private List<string> GetPresentInBoth(IList<string> followerIds, List<string> clientPaths2)
    {
        var clientIds2 = clientPaths2.Select(x => GetClientId(x)).OrderBy(x => x, StringComparer.Ordinal).ToList();

        return followerIds.Intersect(clientIds2).ToList();
    }
}
