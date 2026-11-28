using Newtonsoft.Json;
using Rebalancer.Core;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.Redis;
using Rebalancer.Redis.Clients;
using Rebalancer.Redis.Utils;
using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

namespace Rebalancer.IntegrationTests.Redis;

/// <summary>
///     Requires Docker. ADR-0014 (stale client records expire, guarded by the coordinator's fencing token), ADR-0015
///     (one client hash per resource group) and ADR-0047 (one field per attribute of a record; 6.x records refused while
///     live and expired when old; the 2.x migration is gone since 7.0) against a real Redis.
/// </summary>
public sealed class RedisClientRecordTests
{
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);

    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task ExpiredRecordsAreDeleted_OnlyWhileTheCoordinatorHoldsTheLease(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var mux = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var db = mux.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(db, group, coordinator, 3);

        var coordinatorService = new ClientService(db);
        await coordinatorService.CreateClientAsync(group, coordinator);
        var live = Guid.NewGuid();
        await new ClientService(db).CreateClientAsync(group, live);
        var stale = Guid.NewGuid();
        await SeedRecordAsync(db, RedisHash.GroupKey("Clients", group), stale, DateTime.UtcNow.AddHours(-1));

        Assert.Equal(
            0,
            await coordinatorService.DeleteExpiredClientsAsync(group, coordinator, 2, Retention)
        ); // stale token
        Assert.Equal(1, await coordinatorService.DeleteExpiredClientsAsync(group, coordinator, 3, Retention));

        Assert.Equal(
            new[]
            {
                coordinator, live,
            }.Order(),
            await ClientIdsAsync(db, RedisHash.GroupKey("Clients", group))
        );
    }

    // ADR-0047: a 7.0 coordinator does not act while its group has a 6.x record that is not stopped, however old: it
    // cannot tell a paused 6.x node to stop, so that node could resume with its grant. A stopped (Terminated) 6.x record
    // does not block, and an old one stops blocking once it has expired
    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task AnUnstopped6xRecord_MakesTheCoordinatorRefuseTheGroup_UntilItIsExpired(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var mux = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var db = mux.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(db, group, coordinator, 1); // keep-alive expiry 60 s
        var service = new ClientService(db);
        await service.CreateClientAsync(group, coordinator);
        var key = RedisHash.GroupKey("Clients", group);
        var node6x = Guid.NewGuid();

        await SeedLegacyRecordAsync(db, key, node6x, group, DateTime.UtcNow);
        var refused = await Assert.ThrowsAsync<RebalancerException>(() => service.GetActiveClientsAsync(group));
        Assert.Contains(node6x.ToString(), refused.Message);

        // paused for longer than the keep-alive expiry, with its grant: still refused
        await SeedLegacyRecordAsync(db, key, node6x, group, DateTime.UtcNow.AddMinutes(-2));
        await Assert.ThrowsAsync<RebalancerException>(() => service.GetActiveClientsAsync(group));

        // stopped: no longer blocks
        await SeedLegacyRecordAsync(db, key, node6x, group, DateTime.UtcNow, ClientStatus.Terminated);
        Assert.Equal([coordinator,], (await service.GetActiveClientsAsync(group)).Select(x => x.ClientId));

        // a 6.x node that no longer runs: its record expires after the retention, then the group is coordinated again
        await SeedLegacyRecordAsync(db, key, node6x, group, DateTime.UtcNow.AddMinutes(-2));
        Assert.Equal(1, await service.DeleteExpiredClientsAsync(group, coordinator, 1, TimeSpan.FromMinutes(1)));
        Assert.Equal([coordinator,], (await service.GetActiveClientsAsync(group)).Select(x => x.ClientId));
    }

    // ADR-0047: 6.x records older than the retention are deleted like 7.0 ones, under the same lease guard
    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task AnOld6xRecord_IsExpired_OnlyWhileTheCoordinatorHoldsTheLease(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var mux = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var db = mux.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(db, group, coordinator, 3);
        var service = new ClientService(db);
        await service.CreateClientAsync(group, coordinator);
        var key = RedisHash.GroupKey("Clients", group);
        var old6x = Guid.NewGuid();
        await SeedLegacyRecordAsync(db, key, old6x, group, DateTime.UtcNow.AddHours(-1));

        Assert.Equal(0, await service.DeleteExpiredClientsAsync(group, coordinator, 2, Retention)); // stale token
        Assert.True(await db.HashExistsAsync(key, RedisHash.Encode(old6x)));
        Assert.Equal(1, await service.DeleteExpiredClientsAsync(group, coordinator, 3, Retention));
        Assert.False(await db.HashExistsAsync(key, RedisHash.Encode(old6x)));
        Assert.Equal([coordinator,], await ClientIdsAsync(db, key));
    }

    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task ExpiryWorks_ForARedisAclUserLimitedToItsGroup(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var admin = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var adminDb = admin.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(adminDb, group, coordinator, 1);
        var stale = Guid.NewGuid();
        await SeedRecordAsync(adminDb, RedisHash.GroupKey("Clients", group), stale, DateTime.UtcNow.AddHours(-1));

        // the documented minimal per-group user: no access to the 2.x hash Dictionary:RBR:Clients
        await CreateMinimalGroupUserAsync(adminDb, "orders");
        var options = ConfigurationOptions.Parse(redis.GetConnectionString());
        options.User = "orders-user";
        options.Password = "orders-pass";
        options.AbortOnConnectFail = false;
        using var limited = await ConnectionMultiplexer.ConnectAsync(options);
        var service = new ClientService(limited.GetDatabase());
        await service.CreateClientAsync(group, coordinator);

        Assert.Equal(1, await service.DeleteExpiredClientsAsync(group, coordinator, 1, Retention));
        await Assert.ThrowsAsync<RedisServerException>(() =>
            limited.GetDatabase().HashLengthAsync("Dictionary:RBR:Clients")
        );
    }

    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task ARebalancerClient_WorksEndToEnd_WithTheMinimalPerGroupUser(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var admin = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var adminDb = admin.GetDatabase();
        // provisioned exactly as docs/release-notes/migrating-to-4.0.md shows (4.0 layout, ADR-0020)
        await adminDb.ExecuteAsync(
            "HSET",
            "RBR:Lease:orders",
            "\"orders\"",
            "{\"Name\":\"orders\",\"LeaseExpirySeconds\":5,\"HeartbeatSeconds\":1,\"FencingToken\":0}"
        );
        await adminDb.ExecuteAsync(
            "RPUSH",
            "RBR:Resources:orders",
            "{\"ResourceGroup\":\"orders\",\"ResourceName\":\"r1\"}"
        );
        await CreateMinimalGroupUserAsync(adminDb, "orders");

        var connectionString =
            $"{redis.GetConnectionString()},user=orders-user,password=orders-pass,abortConnect=false";
        using var client = new RebalancerClient(new RedisProvider(connectionString));
        await client.StartAsync(
            "orders",
            new ClientOptions
            {
                AutoRecoveryOnError = false,
            }
        );
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (client.GetCurrentState() != ClientState.Assigned && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }

            Assert.Equal(
                new[]
                {
                    "r1",
                },
                client.GetAssignedResources().Resources
            );
        }
        finally
        {
            await client.StopAsync(TimeSpan.FromSeconds(15));
        }

        // a clean stop deletes the node's own record through the restricted user (ADR-0014)
        Assert.Equal(0, await adminDb.HashLengthAsync(RedisHash.GroupKey("Clients", "orders")));

        // and the user has no access to any shared key (ADR-0020 confirmation)
        using var limited = await ConnectionMultiplexer.ConnectAsync(connectionString);
        await Assert.ThrowsAsync<RedisServerException>(() =>
            limited.GetDatabase().HashLengthAsync("Dictionary:RBR:ResourceGroups")
        );
        await Assert.ThrowsAsync<RedisServerException>(() => limited.GetDatabase().ListLengthAsync("List:RBR:Resources")
        );
    }

    // ADR-0047: a record is one field per attribute; the scripts write single fields and never encode a record, and
    // the resource list is a JSON array of strings, whatever the names
    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task RecordsAreOneFieldPerAttribute(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var mux = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var db = mux.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(db, group, coordinator, 3);
        var service = new ClientService(db);
        IFencedClientService fenced = service;
        var node = Guid.NewGuid();
        await service.CreateClientAsync(group, node);
        var key = RedisHash.GroupKey("Clients", group);

        async Task<Dictionary<string, string>> Fields()
        {
            return (await db.HashGetAllAsync(key)).ToDictionary(x => (string)x.Name!, x => (string)x.Value!);
        }

        Assert.Equal(
            ["coordinator", "keepalive", "resources", "status", "token",],
            (await Fields()).Keys.Select(x => x[(node.ToString("D").Length + 1)..]).Order()
        );
        Assert.Equal("[]", (await Fields())[$"{node:D}:resources"]);

        List<string> names = ["quote\"d", "50%", "x]y[z", "back\\slash", "ünïcode", "", "a,b",];
        await service.SetClientStatusAsync(node, ClientStatus.Active);
        Assert.Equal(
            ModifyClientResult.Ok,
            await fenced.StartActivityAsync(
                group,
                coordinator,
                3,
                [
                    new ClientStartRequest
                    {
                        ClientId = node,
                        AssignedResources = names,
                    },
                ]
            )
        );
        var granted = await service.KeepAliveAsync(node);
        Assert.Equal(names, granted.AssignedResources);
        Assert.Equal(ClientStatus.Active, granted.ClientStatus); // not touched by the coordinator's write
        Assert.Equal(CoordinatorStatus.ResourcesGranted, granted.CoordinatorStatus);
        Assert.Equal(3, granted.FencingToken);
        var fields = await Fields();
        Assert.Equal(((int)ClientStatus.Active).ToString(), fields[$"{node:D}:status"]);
        Assert.Equal("3", fields[$"{node:D}:token"]);
        Assert.Equal(names, JsonConvert.DeserializeObject<List<string>>(fields[$"{node:D}:resources"]));

        await fenced.ResetClientAsync(node);
        var reset = await service.KeepAliveAsync(node);
        Assert.Empty(reset.AssignedResources);
        Assert.Equal(ClientStatus.Waiting, reset.ClientStatus);
        Assert.Equal(3, reset.FencingToken); // kept by the reset
        Assert.True(reset.LastKeepAlive >= granted.LastKeepAlive);
        Assert.Equal(5, (await Fields()).Count);
    }

    // TM-0003 revision 7 (ADR-0037): a script runs under the caller's ACL, so the per-group user cannot reach another
    // group's keys through a script, neither as a declared key nor from inside the script
    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task AScriptOfThePerGroupUser_CannotReachAnotherGroupsKeys(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var admin = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var adminDb = admin.GetDatabase();
        var other = RedisHash.GroupKey("Clients", "invoices");
        await adminDb.HashSetAsync(other, "x", "untouched");
        await CreateMinimalGroupUserAsync(adminDb, "orders");
        var options = ConfigurationOptions.Parse(redis.GetConnectionString());
        options.User = "orders-user";
        options.Password = "orders-pass";
        options.AbortOnConnectFail = false;
        using var limited = await ConnectionMultiplexer.ConnectAsync(options);
        var db = limited.GetDatabase();
        var own = RedisHash.GroupKey("Clients", "orders");

        // refused on both servers, with different messages (Redis 7.0: "The user executing the script can't access
        // ...", Valkey 8.1: "ACL failure in script: No permissions ...")
        await Assert.ThrowsAsync<RedisServerException>(() => db.ScriptEvaluateAsync(
                "return redis.call('HSET', KEYS[1], 'x', 'changed')",
                [other,]
            )
        );
        await Assert.ThrowsAsync<RedisServerException>(() => db.ScriptEvaluateAsync(
                $"return redis.call('HSET', '{other}', 'x', 'changed')",
                [own,]
            )
        );
        Assert.Equal("untouched", await adminDb.HashGetAsync(other, "x"));
        Assert.Equal(1, (int)await db.ScriptEvaluateAsync("return redis.call('HSET', KEYS[1], 'x', 'mine')", [own,]));
    }

    // The documented minimal Redis ACL user for one resource group in 4.0, with no shared keys (ADR-0020; command set
    // first verified 2026-10-18 against redis:7.0 and StackExchange.Redis 3.4.5; the tests using it run on every server
    // in DockerSupport.RedisServers with the current client library): data and transaction commands, TIME for the
    // server clock, ECHO, which the client library's connection handshake requires, and since 6.0 EVAL and EVALSHA for
    // the guarded writes (ADR-0037; the library's SCRIPT LOAD is denied and not needed). Its other handshake commands
    // (CLIENT, CLUSTER, CONFIG GET, INFO, SELECT, SUBSCRIBE) are denied but tolerated by the library.
    private static Task CreateMinimalGroupUserAsync(IDatabase adminDb, string group) =>
        adminDb.ExecuteAsync(
            "ACL",
            "SETUSER",
            $"{group}-user",
            "on",
            $">{group}-pass",
            "resetchannels",
            $"~RBR:Clients:{RedisHash.EscapeKeySegment(group)}",
            $"~RBR:Lease:{RedisHash.EscapeKeySegment(group)}",
            $"~RBR:Resources:{RedisHash.EscapeKeySegment(group)}",
            "+@read",
            "+@write",
            "+@transaction",
            "+time",
            "+echo",
            "+eval", // 6.0: the guarded writes are scripts (ADR-0037, TM-0003 revision 7)
            "+evalsha"
        );

    [Fact]
    public void GroupNamesAreEscapedInKeys() =>
        Assert.Equal("RBR:Clients:a%2Ab%20c%C3%A9", (string)RedisHash.GroupKey("Clients", "a*b cé")!);

    // ADR-0026 against a real Redis: coordinator writes change nothing unless the lease names that coordinator with that
    // token; PRB-0005: a reset record looks like a new registration and keeps its token
    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task CoordinatorWritesNeedTheLease_AndAResetKeepsTheFencingToken(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var mux = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var db = mux.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(db, group, coordinator, 3);
        var service = new ClientService(db);
        IFencedClientService fenced = service;
        var follower = Guid.NewGuid();
        await service.CreateClientAsync(group, follower);
        var targets = (await service.GetActiveClientsAsync(group)).Where(x => x.ClientId == follower).ToList();
        List<ClientStartRequest> grant =
        [
            new()
            {
                ClientId = follower,
                AssignedResources = ["r1",],
            },
        ];

        Assert.True(await fenced.HoldsLeaseAsync(group, coordinator, 3));
        Assert.False(await fenced.HoldsLeaseAsync(group, coordinator, 2));
        Assert.False(await fenced.HoldsLeaseAsync(group, Guid.NewGuid(), 3));

        Assert.Equal(
            ModifyClientResult.FencingTokenViolation,
            await fenced.StartActivityAsync(group, coordinator, 2, grant)
        );
        Assert.Equal(CoordinatorStatus.StopActivity, (await service.KeepAliveAsync(follower)).CoordinatorStatus);
        Assert.Equal(ModifyClientResult.Ok, await fenced.StartActivityAsync(group, coordinator, 3, grant));
        var granted = await service.KeepAliveAsync(follower);
        Assert.Equal(CoordinatorStatus.ResourcesGranted, granted.CoordinatorStatus);
        Assert.Equal(["r1",], granted.AssignedResources);
        Assert.Equal(3, granted.FencingToken); // PRB-0007: the keep-alive carries the grant's token

        Assert.Equal(
            ModifyClientResult.FencingTokenViolation,
            await fenced.StopActivityAsync(group, Guid.NewGuid(), 3, targets)
        );
        Assert.Equal(CoordinatorStatus.ResourcesGranted, (await service.KeepAliveAsync(follower)).CoordinatorStatus);
        Assert.Equal(ModifyClientResult.Ok, await fenced.StopActivityAsync(group, coordinator, 3, targets));
        Assert.Equal(CoordinatorStatus.StopActivity, (await service.KeepAliveAsync(follower)).CoordinatorStatus);

        await fenced.StartActivityAsync(group, coordinator, 3, grant);
        await service.SetClientStatusAsync(follower, ClientStatus.Active);
        await fenced.ResetClientAsync(follower);
        var reset = await service.KeepAliveAsync(follower);
        Assert.Equal(ClientStatus.Waiting, reset.ClientStatus);
        Assert.Equal(CoordinatorStatus.StopActivity, reset.CoordinatorStatus);
        Assert.Equal(3, reset.FencingToken);
        Assert.Empty(reset.AssignedResources);
    }

    // ADR-0036 (PRB-0009): the coordinator writes the client records one at a time, so a grant that fails on one
    // record keeps the records written before it; each write is still fenced and guarded by the lease
    [SkippableTheory]
    [MemberData(nameof(DockerSupport.RedisServers), MemberType = typeof(DockerSupport))]
    public async Task AGrantThatFailsOnOneRecord_KeepsTheRecordsWrittenBeforeIt(string image)
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var redis = new RedisBuilder(image).Build();
        await redis.StartAsync();
        using var mux = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var db = mux.GetDatabase();
        const string group = "orders";
        var coordinator = Guid.NewGuid();
        SeedLease(db, group, coordinator, 3);
        var service = new ClientService(db);
        IFencedClientService fenced = service;
        Guid first = Guid.NewGuid(), fencedOut = Guid.NewGuid(), last = Guid.NewGuid();
        foreach (var id in new[]
                 {
                     first, fencedOut, last,
                 })
        {
            await service.CreateClientAsync(group, id);
        }

        // a newer coordinator already wrote this record
        var key = RedisHash.GroupKey("Clients", group);
        await db.HashSetAsync(key, $"{fencedOut:D}:token", 4);

        Assert.Equal(
            ModifyClientResult.FencingTokenViolation,
            await fenced.StartActivityAsync(
                group,
                coordinator,
                3,
                [
                    new ClientStartRequest
                    {
                        ClientId = first,
                        AssignedResources = ["r1",],
                    },
                    new ClientStartRequest
                    {
                        ClientId = fencedOut,
                        AssignedResources = ["r2",],
                    },
                    new ClientStartRequest
                    {
                        ClientId = last,
                        AssignedResources = ["r3",],
                    },
                ]
            )
        );

        var written = await service.KeepAliveAsync(first);
        Assert.Equal(CoordinatorStatus.ResourcesGranted, written.CoordinatorStatus);
        Assert.Equal(["r1",], written.AssignedResources);
        Assert.Equal(CoordinatorStatus.StopActivity, (await service.KeepAliveAsync(fencedOut)).CoordinatorStatus);
        Assert.Equal(4, (await service.KeepAliveAsync(fencedOut)).FencingToken);
        Assert.Equal(CoordinatorStatus.StopActivity, (await service.KeepAliveAsync(last)).CoordinatorStatus);
    }

    private static void SeedLease(IDatabase db, string group, Guid coordinator, int fencingToken) =>
        db.HashSet(
            RedisHash.LeaseKey(group),
            RedisHash.Encode(group),
            RedisHash.Encode(
                new ResourceGroup
                {
                    Name = group,
                    CoordinatorId = coordinator,
                    FencingToken = fencingToken,
                    LastCoordinatorRenewal = DateTime.UtcNow,
                    LeaseExpirySeconds = 60,
                    HeartbeatSeconds = 25,
                }
            )
        );

    // a 7.0 record (ADR-0047), as CreateClientAsync writes it, with the given keep-alive
    private static Task SeedRecordAsync(IDatabase db, RedisKey key, Guid id, DateTime lastKeepAlive) =>
        db.HashSetAsync(
            key,
            [
                new HashEntry($"{id:D}:keepalive", lastKeepAlive.Ticks), new HashEntry($"{id:D}:status", 0),
                new HashEntry($"{id:D}:coordinator", 1), new HashEntry($"{id:D}:token", 1),
                new HashEntry($"{id:D}:resources", "[]"),
            ]
        );

    // a 6.x record: one field named after the JSON-encoded client id, the whole record as Newtonsoft JSON
    private static Task SeedLegacyRecordAsync(
        IDatabase db,
        RedisKey key,
        Guid id,
        string group,
        DateTime lastKeepAlive,
        ClientStatus status = ClientStatus.Active
    ) =>
        db.HashSetAsync(
            key,
            RedisHash.Encode(id),
            RedisHash.Encode(
                new Client
                {
                    ClientId = id,
                    ResourceGroup = group,
                    LastKeepAlive = lastKeepAlive,
                    ClientStatus = status,
                    CoordinatorStatus = CoordinatorStatus.ResourcesGranted,
                    FencingToken = 1,
                }
            )
        );

    // the ids of the 7.0 records in a group hash
    private static async Task<List<Guid>> ClientIdsAsync(IDatabase db, RedisKey key) =>
        (await db.HashKeysAsync(key)).Select(x => (string)x!)
        .Where(x => x.EndsWith(":token"))
        .Select(x => Guid.Parse(x[..x.IndexOf(':')]))
        .Order()
        .ToList();
}
