using Rebalancer.Core;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.Redis.Utils;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Rebalancer.Redis.Clients;

/// <summary>
///     The client records of a Redis group: one hash per group (ADR-0015, ADR-0020), one field per attribute of a
///     record (ADR-0047, <see cref="RedisClientRecord" />), every conditional write a script (ADR-0037).
/// </summary>
internal class ClientService : IClientService, IFencedClientService
{
    private readonly IDatabase cache;

    // one provider, one resource group: set when this provider's client registers
    private RedisKey? clientsKey;
    private string resourceGroupName = string.Empty;

    public ClientService(IDatabase cache)
    {
        this.cache = cache;
    }

    private RedisKey ClientsKey =>
        clientsKey ?? throw new RebalancerException("No client has registered with this service");

    // one HSET of all five fields: the record appears whole
    public async Task CreateClientAsync(string resourceGroup, Guid clientId)
    {
        clientsKey = RedisHash.GroupKey("Clients", resourceGroup);
        resourceGroupName = resourceGroup;
        var now = await RedisHash.GetServerTimeAsync(cache);
        await cache.HashSetAsync(ClientsKey, RedisClientRecord.NewRecord(clientId, now));
    }

    /// <exception cref="RebalancerException">
    ///     ADR-0047: the group has a 6.x record that is not stopped. 6.x and 7.0 nodes
    ///     cannot see each other's records, so a 7.0 coordinator must not act while a 6.x node may still process resources;
    ///     upgrade every node of a Redis group at once.
    /// </exception>
    public async Task<List<Client>> GetActiveClientsAsync(string resourceGroup)
    {
        var entries = await cache.HashGetAllAsync(RedisHash.GroupKey("Clients", resourceGroup));
        var now = await RedisHash.GetServerTimeAsync(cache);
        var (records, legacy) = RedisClientRecord.Parse(entries, resourceGroup);
        if (legacy.Count > 0)
        {
            RefuseUnstoppedLegacyRecords(resourceGroup, legacy);
        }

        var clients = records.Select(x => x.Client)
            .Where(x => x.ClientStatus == ClientStatus.Waiting || x.ClientStatus == ClientStatus.Active)
            .ToList();
        clients.ForEach(x => x.TimeNow = now);
        return clients;
    }

    // ADR-0037: changes the keep-alive only, in a script, so it never conflicts with the coordinator's writes
    public async Task<Client> KeepAliveAsync(Guid clientId)
    {
        var key = clientsKey ?? throw new ClientNotFoundException(clientId);
        var now = await RedisHash.GetServerTimeAsync(cache);
        var values = await RedisScripts.KeepAliveAsync(cache, key, clientId, now.Ticks);
        return values == null ? throw new ClientNotFoundException(clientId)
            : RedisClientRecord.FromValues(clientId, resourceGroupName, values);
    }

    public Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus) =>
        RedisScripts.SetStatusAsync(cache, ClientsKey, clientId, (int)clientStatus);

    public Task<ModifyClientResult> StartActivityAsync(
        int fencingToken,
        List<ClientStartRequest> clientStartRequests
    ) =>
        StartActivityAsync(null, Guid.Empty, fencingToken, clientStartRequests);

    public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> clients) =>
        StopActivityAsync(null, Guid.Empty, fencingToken, clients);

    public async Task DeleteClientAsync(Guid clientId) =>
        await cache.HashDeleteAsync(ClientsKey, RedisClientRecord.AllFields(clientId));

    public async Task<int> DeleteExpiredClientsAsync(
        string resourceGroup,
        Guid coordinatorClientId,
        int fencingToken,
        TimeSpan retention
    )
    {
        if ((await GetLeaseIfHeldAsync(resourceGroup, coordinatorClientId, fencingToken)).IsNull)
        {
            return 0;
        }

        var groupKey = RedisHash.GroupKey("Clients", resourceGroup);
        var now = await RedisHash.GetServerTimeAsync(cache);
        var (records, legacy) = RedisClientRecord.Parse(await cache.HashGetAllAsync(groupKey), resourceGroup);
        var expired = records.Where(x =>
                x.Client.ClientId != coordinatorClientId && now - x.Client.LastKeepAlive > retention
            )
            .Select(x => (x.Client.ClientId, x.KeepAlive))
            .ToList();
        // ADR-0047: 6.x records of processes gone since, e.g. a 6.x node that crashed before the upgrade
        var expiredLegacy = legacy.Where(x => now - RedisHash.Decode<Client>(x.Value).LastKeepAlive > retention)
            .ToList();

        // only records still unchanged (not kept alive meanwhile), and only while this coordinator holds the same lease
        // (fencing guard, ADR-0014); scripts, so other writes cannot make them fail (ADR-0037)
        var deleted = 0;
        if (expired.Count > 0)
        {
            deleted += await RedisScripts.DeleteUnchangedWhileHoldingLeaseAsync(
                cache,
                groupKey,
                RedisHash.LeaseKey(resourceGroup),
                RedisHash.Encode(resourceGroup),
                coordinatorClientId,
                fencingToken,
                expired
            );
        }

        if (expiredLegacy.Count > 0)
        {
            deleted += await RedisScripts.DeleteLegacyUnchangedWhileHoldingLeaseAsync(
                cache,
                groupKey,
                RedisHash.LeaseKey(resourceGroup),
                RedisHash.Encode(resourceGroup),
                coordinatorClientId,
                fencingToken,
                expiredLegacy
            );
        }

        return deleted;
    }

    public async Task<bool> HoldsLeaseAsync(string resourceGroup, Guid coordinatorClientId, int fencingToken) =>
        !(await GetLeaseIfHeldAsync(resourceGroup, coordinatorClientId, fencingToken)).IsNull;

    // resourceGroup null: no lease guard (the public IClientService members)
    public Task<ModifyClientResult> StartActivityAsync(
        string? resourceGroup,
        Guid coordinatorClientId,
        int fencingToken,
        List<ClientStartRequest> clientStartRequests
    ) =>
        ModifyClientsAsync(
            resourceGroup,
            coordinatorClientId,
            fencingToken,
            clientStartRequests.Select(x => (x.ClientId, CoordinatorStatus.ResourcesGranted, x.AssignedResources))
                .ToList()
        );

    // resourceGroup null: no lease guard (the public IClientService members)
    public Task<ModifyClientResult> StopActivityAsync(
        string? resourceGroup,
        Guid coordinatorClientId,
        int fencingToken,
        List<Client> clients
    ) =>
        ModifyClientsAsync(
            resourceGroup,
            coordinatorClientId,
            fencingToken,
            clients.Select(x => (x.ClientId, CoordinatorStatus.StopActivity, new List<string>())).ToList()
        );

    // PRB-0005: as a new registration would write it, keeping the record's fencing token and keep-alive
    public Task ResetClientAsync(Guid clientId) =>
        RedisScripts.ResetAsync(
            cache,
            ClientsKey,
            clientId,
            (int)ClientStatus.Waiting,
            (int)CoordinatorStatus.StopActivity,
            RedisClientRecord.EncodeResources([])
        );

    /// <summary>
    ///     Writes the clients one at a time, in the given order (ADR-0036; the coordinator puts its own record first):
    ///     each record is written only if it exists and has not seen a newer fencing token (and, given
    ///     <paramref name="resourceGroup" />, the lease still names <paramref name="coordinatorClientId" /> with that token).
    ///     The first record that fails stops the loop; the records written before it stay written.
    /// </summary>
    private async Task<ModifyClientResult> ModifyClientsAsync(
        string? resourceGroup,
        Guid coordinatorClientId,
        int fencingToken,
        List<(Guid ClientId, CoordinatorStatus Status, List<string> Resources)> writes
    )
    {
        foreach (var (clientId, status, resources) in writes)
        {
            var written = await RedisScripts.GrantOrStopAsync(
                cache,
                ClientsKey,
                resourceGroup == null ? ClientsKey : RedisHash.LeaseKey(resourceGroup),
                clientId,
                resourceGroup == null ? null : (string?)RedisHash.Encode(resourceGroup),
                coordinatorClientId,
                fencingToken,
                (int)status,
                RedisClientRecord.EncodeResources(resources)
            );
            if (!written)
            {
                return ModifyClientResult.FencingTokenViolation;
            }
        }

        return ModifyClientResult.Ok;
    }

    // ADR-0047: a 6.x record that is not stopped (Waiting or Active), whatever its age. A 7.0 coordinator cannot tell a
    // 6.x node to stop (it does not write that format), so a 6.x node that was only paused could resume with its grant
    // and process resources a 7.0 node was given meanwhile. The coordinator expires old records before it reads the
    // clients, so the record of a 6.x node that crashed stops blocking the group after the retention
    private static void RefuseUnstoppedLegacyRecords(string resourceGroup, List<HashEntry> legacy)
    {
        var unstopped = legacy.Select(x => RedisHash.Decode<Client>(x.Value))
            .Where(x => x.ClientStatus == ClientStatus.Waiting || x.ClientStatus == ClientStatus.Active)
            .Select(x => x.ClientId)
            .ToList();
        if (unstopped.Count > 0)
        {
            throw new RebalancerException(
                $"Resource group {resourceGroup} has client records of Rebalancer 6.x that are not stopped ({string.Join(", ", unstopped)}): " +
                "6.x and 7.0 nodes cannot share a Redis group; upgrade every node of the group at once (ADR-0047). " +
                "The record of a 6.x node that no longer runs is deleted after the client record retention"
            );
        }
    }

    // the raw lease record if coordinatorClientId still holds the lease with fencingToken, otherwise RedisValue.Null
    private async Task<RedisValue> GetLeaseIfHeldAsync(string resourceGroup, Guid coordinatorClientId, int fencingToken)
    {
        var lease = await cache.HashGetAsync(RedisHash.LeaseKey(resourceGroup), RedisHash.Encode(resourceGroup));
        if (lease.IsNull)
        {
            return RedisValue.Null;
        }

        var group = RedisHash.Decode<ResourceGroup>(lease);
        return group.CoordinatorId == coordinatorClientId && group.FencingToken == fencingToken ? lease
            : RedisValue.Null;
    }
}
