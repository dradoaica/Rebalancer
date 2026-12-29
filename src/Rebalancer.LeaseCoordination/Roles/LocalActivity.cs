using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Store;
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    /// <summary>For the roles: runs the stop handlers, then reports the assignment pending. A handler's exception propagates.</summary>
    public void Stop(OnChangeActions onChangeActions)
    {
        store.Contact.RunHandlers(() => InvokeStopHandlers(onChangeActions));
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

    /// <summary>For the roles: runs the start handlers. A handler's exception propagates.</summary>
    public void Start(OnChangeActions onChangeActions, List<string> resources) =>
        store.Contact.RunHandlers(() =>
            {
                foreach (var onStartAction in onChangeActions.OnStartActions)
                {
                    onStartAction.Invoke(resources);
                }
            }
        );

    /// <summary>For the client loop, which also stops the handlers after contact with the store was lost (ADR-0049).</summary>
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
        ClientEvent clientEvent,
        OnChangeActions onChangeActions
    )
    {
        try
        {
            return (await KeepAliveAsync(clientService, clientId, clientEvent), false);
        }
        catch (ClientNotFoundException)
        {
            logger.Warn(clientId.ToString(), "Client record expired: stopping local activity and registering again");
            StopIfAssigned(onChangeActions);
            await clientService.CreateClientAsync(clientEvent.ResourceGroup, clientId);
            return (await KeepAliveAsync(clientService, clientId, clientEvent), true);
        }
    }

    private async Task<Client> KeepAliveAsync(IClientService clientService, Guid clientId, ClientEvent clientEvent)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var self = await clientService.KeepAliveAsync(clientId);
        store.Contact.Confirm(startedAt, clientEvent.KeepAliveExpiryPeriod);
        return self;
    }
}
