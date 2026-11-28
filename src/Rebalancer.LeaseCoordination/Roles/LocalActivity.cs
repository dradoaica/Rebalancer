using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Store;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rebalancer.LeaseCoordination.Roles;

/// <summary>
///     This node's resource handlers and the assignment it reports. The coordinator, the follower and the client loop
///     stop the handlers only through here, so every path stops them the same way (PRB-0010).
/// </summary>
internal sealed class LocalActivity
{
    private readonly ResourceGroupStore store;

    public LocalActivity(ResourceGroupStore store)
    {
        this.store = store;
    }

    /// <summary>True from a grant (with or without resources) until the next stop.</summary>
    public bool IsAssigned => store.GetResources().AssignmentStatus != AssignmentStatus.AssignmentInProgress;

    /// <summary>Runs the stop handlers, then reports the assignment pending. A handler's exception propagates.</summary>
    public void Stop(OnChangeActions onChangeActions)
    {
        InvokeStopHandlers(onChangeActions);
        MarkPending();
    }

    /// <summary>As <see cref="Stop" />, only if the handlers were assigned.</summary>
    public void StopIfAssigned(OnChangeActions onChangeActions)
    {
        if (IsAssigned)
        {
            Stop(onChangeActions);
        }
    }

    public void InvokeStopHandlers(OnChangeActions onChangeActions)
    {
        foreach (var onStopAction in onChangeActions.OnStopActions)
        {
            onStopAction.Invoke();
        }
    }

    /// <summary>No resources, assignment in progress: what the node reports while its handlers are stopped.</summary>
    public void MarkPending() =>
        store.SetResources(
            new SetResourcesRequest
            {
                AssignmentStatus = AssignmentStatus.AssignmentInProgress,
                Resources = new List<string>(),
            }
        );

    // ADR-0014: a record can expire while this node is paused. The node may still run resources that were reassigned
    // since, so it stops them before it registers again (the same safety rule as for a demoted coordinator).
    public async Task<(Client Self, bool ReRegistered)> KeepAliveOrReRegisterAsync(
        IClientService clientService,
        IRebalancerLogger logger,
        Guid clientId,
        string resourceGroup,
        OnChangeActions onChangeActions
    )
    {
        try
        {
            return (await clientService.KeepAliveAsync(clientId), false);
        }
        catch (ClientNotFoundException)
        {
            logger.Warn(clientId.ToString(), "Client record expired: stopping local activity and registering again");
            StopIfAssigned(onChangeActions);
            await clientService.CreateClientAsync(resourceGroup, clientId);
            return (await clientService.KeepAliveAsync(clientId), true);
        }
    }
}
