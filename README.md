# Rebalancer (forked from [Jack Vanlightly](https://github.com/Vanlightly) and improved)

Create Kafka style consumer groups in other technologies. Rebalancer was born of the need for consumer groups with
RabbitMQ. But Rebalancer is completely technology-agnostic and will balance activity over any group of resources across
a group of participating nodes.

## Use cases

- Create Kafka-like "consumer groups" with messaging technologies like RabbitMQ, SQS, etc. On RabbitMQ 3.8+ read
  [RabbitMQ: ordered consumer groups with Rebalancer or with super streams](docs/guides/rabbitmq-ordered-consumer-groups.md)
  first: single active consumer and super streams now cover much of this natively.

- Consume a group of resources such as file shares, FTPs, S3 buckets between the instances of a scaled-out application.

- Single Active-Consumer / Active-Backup

- Create an application cluster that consumes a single resource in a highly available manner. The cluster leader
  (Coordinator) consumes the single resource, and the other nodes (Followers) remain idle in backup in case the leader
  dies.

### Balancing assignment of multiple resources over multiples nodes

![](https://raw.githubusercontent.com/dradoaica/Rebalancer/main/docs/images/RebalancerMultipleNodesMultipleResources.png)

### Consuming from a single resource with backup nodes in case of failure

![](https://raw.githubusercontent.com/dradoaica/Rebalancer/main/docs/images/RebalancerBackupNodes.png)

## Concepts

This repository contains Rebalancer's .NET implementation:

- protocols for resource-allocation algorithms
- TLA+ specifications that verify the protocols
- code libraries for the supported backends

The important terms are:

- Resource Group = Group of Nodes + Group of Resources

When a node becomes active, it notifies the other nodes. One node is the Coordinator (leader) and the rest are
Followers. The Coordinator has the job to assign resources to nodes. It monitors the coming and going of nodes, as well
as changes to the number of resources available to the resource group. When any change happens to the nodes or
resources, then the Coordinator triggers a rebalancing.

ZooKeeper supports two rebalancing modes: a resource barrier and a global barrier. In ZooKeeper's global-barrier mode:

1. The Coordinator orders all Followers to stop activity.

2. Once activity has stopped, the Coordinator distributes the resource identifiers equally between the Followers and
   itself.

3. The final step is that the Coordinator notifies each Follower of the resources it has been assigned and can start its
   activity (consuming, reading, writing, etc.).

SQL Server, PostgreSQL, and Redis use the lease-based coordinator/follower protocol described in the
[architecture overview](docs/architecture/rebalancer-overview.md).

Leader election determines who the Coordinator is. If the Coordinator dies, then a Follower takes its place. Leader
election and metadata storage are performed via a backing metadata store; this library implements ZooKeeper, Redis (also
on Valkey), SQL Server (serializable transactions) and PostgreSQL (row locks). Other consensus services (etcd, Consul)
or RDBMSs (Oracle, MySQL) would fit the same pattern but are not implemented. All communication between nodes is also
performed via this backing metadata store.

## Languages and Backends

This repository is the .NET implementation: `Rebalancer.Core`, `Rebalancer.LeaseCoordination` (shared by SQL Server,
Redis, and PostgreSQL), one package for each of the four backends (`Rebalancer.ZooKeeper`, `Rebalancer.Redis`,
`Rebalancer.SqlServer`, `Rebalancer.PostgreSql`), and optional packages for dependency injection
(`Rebalancer.Extensions.DependencyInjection`) and health checks (`Rebalancer.Extensions.Diagnostics.HealthChecks`).
NuGet installs `Rebalancer.LeaseCoordination` with the SQL Server, Redis, and PostgreSQL packages (ADR-0029).

Supported servers: Redis (tested on 7.0) and Valkey (tested on 8.1.11; ADR-0031), SQL Server (tested on 2022),
PostgreSQL (tested on 17.8; ADR-0030), and ZooKeeper (tested on 3.8). Other versions are not claimed. The packages
target .NET 10 (`net10.0`, since 5.0; [ADR-0033](docs/adrs/0033-target-net-10-only.md)); 4.x targets
`netstandard2.1`.
Other languages would need their own implementation of the protocol.

## Documentation

- [RabbitMQ: ordered consumer groups with Rebalancer or with super streams](docs/guides/rabbitmq-ordered-consumer-groups.md)
  — guide and the two RabbitMQ examples
- [Traceability matrix](docs/traceability-matrix.md) — ADRs, user stories, and paths under `src/`, `examples/`, and
  `tests/`
- [Product baseline (.NET)](docs/initial-product-specs/rebalancer-product-baseline.md) — scope, non-goals, v2 themes
- [Architecture overview](docs/architecture/rebalancer-overview.md) — component diagram
- [Architectural decision records](docs/adrs/) — `docs/adrs/`
- [User stories](docs/user-stories/) — `docs/user-stories/`
- [Release notes 7.1.0](docs/release-notes/7.1.0.md) — safety fixes: a node cut off from SQL Server, PostgreSQL or Redis
  stops before the others take over; in ZooKeeper's global-barrier mode no resource is processed twice when a node joins
  while another starts (**upgrade every node**); a client can be started again after a failed start; four unused members
  deprecated
- [Release notes 7.0.1](docs/release-notes/7.0.1.md) — dependency updates on the .NET 10 line; no API, behavior or
  data change
- [Release notes 7.0.0](docs/release-notes/7.0.0.md) and [migration guide](docs/release-notes/migrating-to-7.0.md) —
  Redis groups upgrade all nodes at once (client records as hash fields), the blocking wait and
  `ClientState.NoProvider` removed, nullable annotations, fewer resources move at a rebalance, Unicode names on SQL
  Server (optional upgrade), resource names with commas
- [Release notes 6.1.0](docs/release-notes/6.1.0.md) — async client API (`await using`, async handlers,
  `WaitForAssignmentAsync`), a hosted client for the Generic Host, three fixes for SQL Server / PostgreSQL / Redis
  (PRB-0010, PRB-0011, PRB-0012), SQL Server client records stored by group (optional upgrade), releases published from
  GitHub releases
- [Release notes 6.0.0](docs/release-notes/6.0.0.md) and [migration guide](docs/release-notes/migrating-to-6.0.md) —
  Redis writes as server-side scripts (per-group ACL user: add `+eval +evalsha`), the types deprecated in 5.2 internal
- [Release notes 5.2.0](docs/release-notes/5.2.0.md) — a Redis group settles more reliably over slow links,
  types deprecated for 6.0 (warning RBR0034), `ClientNotFoundException` public, tests and a scan before every release
- [Release notes 5.1.0](docs/release-notes/5.1.0.md) — fixes from the 5.0 review: fencing tokens in SQL Server /
  PostgreSQL keep-alives, the SQL Server lease time after a lock wait, `RecreateClientAsync` on SQL Server / PostgreSQL
- [Release notes 5.0.0](docs/release-notes/5.0.0.md) and [migration guide](docs/release-notes/migrating-to-5.0.md) —
  PostgreSQL backend, Valkey support, .NET 10 requirement, the SQL Server / Redis service types moved to
  `Rebalancer.LeaseCoordination` (source-breaking for code that names them), and a SQL Server schema fix
- [Release notes 4.3.2](docs/release-notes/4.3.2.md) — every client reports `Stopped` after `StopAsync`; SQL Server /
  Redis apply `OnAssignmentDelay` once per assignment, not before every heartbeat
- [Release notes 4.3.1](docs/release-notes/4.3.1.md) — SQL Server / Redis: `StopAsync` raises `OnUnassignment`;
  network fault tests
- [Release notes 4.3.0](docs/release-notes/4.3.0.md) — coordination safety fixes found with TLA+ (SQL Server, Redis,
  ZooKeeper); ZooKeeper handlers stop when the connection is lost; upgrade every node of a group
- [Release notes 4.2.1](docs/release-notes/4.2.1.md) — **security:** CVE-2026-84008 in a SQL Server dependency; upgrade
- [Release notes 4.2.0](docs/release-notes/4.2.0.md) — SQL Server / Redis report `Aborted`; health-check and Redis fixes
- [Release notes 4.1.0](docs/release-notes/4.1.0.md) — metrics and traces, health check package, randomised tests
- [Release notes 4.0.0](docs/release-notes/4.0.0.md) and [migration guide](docs/release-notes/migrating-to-4.0.md) —
  Redis: each resource group in its own keys (breaking for Redis provisioning). **Known issue:** upgrade to 4.1.0 or
  later before rolling a Redis group back to 3.x
  ([details](docs/release-notes/4.0.0.md#known-issue-resources-doubled-after-a-rollback-fixed-in-410))
- [Release notes 3.2.0](docs/release-notes/3.2.0.md) — Redis warning ahead of 4.0, SQL Server least-privilege role,
  ZooKeeper znode runbook
- [Release notes 3.1.0](docs/release-notes/3.1.0.md) — unresponsive followers are told to stop (PRB-0003)
- [Release notes 3.0.0](docs/release-notes/3.0.0.md) and [migration guide](docs/release-notes/migrating-to-3.0.md) —
  breaking changes
- [Release notes 2.2.0](docs/release-notes/2.2.0.md) — deprecations ahead of 3.0
- [Release notes 2.1.0](docs/release-notes/2.1.0.md) — behavior changes, upgrade notes (Redis: upgrade all nodes at
  once)
- [Threat models](docs/threat-models/) — ZooKeeper, SQL Server, Redis, and PostgreSQL backends
- [Change records](docs/change-records/) and [problem records](docs/problem-records/) — releases and defects (renumbered
  on 2026-10-19; the READMEs map the old identifiers)

### Contributors and AI agents

- [`.agents/AGENTS.md`](.agents/AGENTS.md) — canonical instructions for all agents; root [`AGENTS.md`](AGENTS.md) and
  vendor adapters defer to it.
- [`docs/initial-product-specs/README.md`](docs/initial-product-specs/README.md) — start here for spec-first product
  work.
- [`README(cogov-a-sdlc).md`](README%28cogov-a-sdlc%29.md) — overview of the co-governed SDLC layout (single vs.
  multi-repo, `docs/` artifacts).

### Dependency injection

Reference `Rebalancer.Extensions.DependencyInjection` and register the backend you use, for example:

```csharp
var services = new ServiceCollection();
services.AddRebalancerSqlServer(connectionString);
await using var provider = services.BuildServiceProvider();
var client = provider.GetRequiredService<RebalancerClient>();
```

Alternatively use `AddRebalancerPostgreSql`, `AddRebalancerRedis`, `AddRebalancerZooKeeper`, or
`AddRebalancerProvider(_ => new MyProvider(...))`. Without DI, pass the provider explicitly:
`new RebalancerClient(new SqlServerProvider(connectionString))`.

For a client that lives as long as the host (.NET Generic Host, since 6.1,
[ADR-0039](docs/adrs/0039-hosted-service-registration-of-a-rebalancer-client.md)), register a hosted client per group
with an `IRebalancerHandler`; it starts with the host and stops, its unassignment awaited, before the host exits:

```csharp
builder.Services.AddRebalancerHostedClient<OrdersHandler>("orders", _ => new SqlServerProvider(connectionString));
builder.Services.AddHealthChecks().AddRebalancerHostedClient("orders");
```

Without DI, the client is async too
(6.1, [ADR-0038](docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md)):
`await using var client = …`, `client.AddOnAssignmentHandler(async (args, token) => …)`,
`client.AddOnUnassignmentHandler(async token => …)` and `await client.WaitForAssignmentAsync(token)`.

Since 3.0 there is no static `Providers.Register` registry and no parameterless `RebalancerClient()`
([ADR 0013](docs/adrs/0013-explicit-providers-only-remove-static-registry.md)). Upgrading from 2.x:
[migration guide](docs/release-notes/migrating-to-3.0.md).

### Provider lifetime

A `RebalancerClient` owns its provider: disposing the client (also after `StopAsync`) disposes a provider that
implements `IDisposable`. `RedisProvider` does, and closes its Redis connection. Use one provider instance per client;
the DI registrations above already resolve a new provider for every client
([ADR-0016](docs/adrs/0016-rebalancer-client-owns-its-provider.md)).

### Metrics, traces and health

Rebalancer emits metrics and traces through `System.Diagnostics`
([ADR-0022](docs/adrs/0022-rebalancing-telemetry-contract.md)); collect them with OpenTelemetry:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter(RebalancerTelemetry.MeterName))
    .WithTracing(t => t.AddSource(RebalancerTelemetry.ActivitySourceName));
```

The package `Rebalancer.Extensions.Diagnostics.HealthChecks` adds a health check for a client your host started
([ADR-0023](docs/adrs/0023-health-check-for-a-rebalancer-client.md)):
`services.AddHealthChecks().AddRebalancerClient("rebalancer", client)`. Instrument names and health states:
[release notes 4.1.0](docs/release-notes/4.1.0.md).

### Errors and `OnAborted`

`OnAborted` reports an error; it does not always mean the client has stopped. ZooKeeper raises it only when the client
gives up. SQL Server, PostgreSQL and Redis raise it for every error: with `ClientOptions.AutoRecoveryOnError` the client
restarts after `RestartDelay` and is assigned again; without it the client gives up and (since 4.2.0) reports
`ClientState.Aborted`. Check `GetCurrentState()` to know whether a client still takes part; the health check does
this for you.

### Operating the backends

- **SQL Server:** create the schema from [`db/sqlserver/`](db/sqlserver/) and give the nodes' login only the role
  `rebalancer_node` ([`db/sqlserver/RebalancerLeastPrivilege.sql`](db/sqlserver/RebalancerLeastPrivilege.sql)). Since
  7.0 group and resource names are `NVARCHAR` and may use any Unicode character
  ([ADR-0048](docs/adrs/0048-unicode-group-and-resource-names-on-sql-server.md)); a group has at most 100 characters and
  a resource name at most 350, which together fill the table's 900-byte key
  ([PRB-0008](docs/problem-records/PRB-0008-resource-key-can-exceed-sql-server-index-limit.md)). A database created
  before 7.0 keeps `VARCHAR` names, and with them the limit that characters outside its code page are stored as `?`,
  until its schema owner runs the optional
  [`db/sqlserver/upgrade/7.0-unicode-names.sql`](db/sqlserver/upgrade/7.0-unicode-names.sql) (rollback script
  alongside).
- **PostgreSQL:** create the schema from [`db/postgresql/`](db/postgresql/) (the same three scripts as for SQL Server)
  and make the nodes' logins members of the role `rebalancer_node`
  ([`db/postgresql/RebalancerLeastPrivilege.sql`](db/postgresql/RebalancerLeastPrivilege.sql)); groups and resources
  are rows you insert into `rbr.resource_groups` and `rbr.resources`. From the threat model
  ([TM-0004](docs/threat-models/TM-0004-postgresql-coordination.md)):
    - use TLS with full certificate and host-name verification in the connection string;
    - with standbys, use synchronous replication for this database, or a lease expiry longer than your failover time:
      an asynchronous standby can lose the last lease renewal when it is promoted (T4);
    - bound the connection pool (`Maximum Pool Size`) so that nodes times pool size stays below `max_connections` (D4);
    - a node that stalls inside a lease transaction is cut off by the server after half the lease expiry, so the others
      continue; the backend sets these timeouts itself (D2).
- **Redis:** since 4.0 a group lives in `RBR:Lease:{group}`, `RBR:Resources:{group}` and `RBR:Clients:{group}`; the
  first 4.0 node moves a 3.x group automatically. Provisioning, the per-group ACL user, and rollback:
  [migrating-to-4.0.md](docs/release-notes/migrating-to-4.0.md). From 3.x to 4.0, upgrade all nodes of a group at
  once. Since 6.0 the per-group ACL user also needs `+eval +evalsha`, as the writes are server-side scripts
  ([migrating-to-6.0.md](docs/release-notes/migrating-to-6.0.md), ADR-0037). Valkey 8.1 works the same way, including
  the per-group ACL user (ADR-0031).
- **ZooKeeper:** pass credentials (or an explicit ACL); secure the znodes you create with the runbook in
  [`src/Rebalancer.ZooKeeper/README.md`](src/Rebalancer.ZooKeeper/README.md). A client stops its handlers as soon as
  it loses its connection and restarts them if its session survives, so stop handlers must finish within about a third
  of the session timeout ([ADR-0028](docs/adrs/0028-zookeeper-client-stops-handlers-when-disconnected.md)).
- **SQL Server, PostgreSQL, Redis:** since 7.1 a node stops its handlers when two thirds of the lease expiry have passed
  without contact with the store, so `OnAborted` and stop handlers together must finish within about a third of the
  lease expiry; keep start handlers short too, and the heartbeat no longer than the expiry
  ([ADR-0049](docs/adrs/0049-lease-based-node-stops-its-handlers-when-it-loses-the-store.md)).
- **All backends:** keep the lease expiry (ZooKeeper: the session timeout) well above the longest pause a node can
  have (GC, VM freeze); a resumed node, coordinator or follower, stops at its first tick, but its handlers may run
  briefly before that ([ADR-0019](docs/adrs/0019-stop-unresponsive-followers-holding-reassigned-resources.md),
  [ADR-0021](docs/adrs/0021-assignment-generation-for-resource-handlers.md),
  [ADR-0026](docs/adrs/0026-coordinator-acts-only-under-a-valid-lease.md)).

### Building and testing

- Solution: [Rebalancer.slnx](Rebalancer.slnx)
- **`tests/Rebalancer.UnitTests`** — DI registration, provider lifecycle, API contract, lease decisions, record expiry,
  coordinator demotion and lease guard, unresponsive followers, ZooKeeper barrier ownership and suspension on
  disconnect, the state after a stop and the assignment delay, the `StopAsync` overloads and `Dispose`, and the
  ZooKeeper DI defaults (no Docker).
- **`tests/Rebalancer.IntegrationTests`** — Redis/SQL Server/PostgreSQL tests use **Testcontainers** (**Docker**; tests
  **skip** if unavailable; every Redis test runs on both Redis and Valkey): assignment safety, paused follower, a
  coordinator stalled anywhere, at its barrier or right after granting, a follower recovering from a store error and a
  clean stop raising `OnUnassignment` and reporting `Stopped` (`*PausedNodeTests`), nodes coming and going over a slow,
  lossy link and a node cut off from its store (`*NetworkFaultTests`), an assignment delay longer than the keep-alive expiry (`*AssignmentDelayTests`),
  client-record expiry and the coordinator's lease guard, the SQL Server and PostgreSQL least-privilege roles, a
  PostgreSQL node stalled holding a row lock and objects shadowing the `rbr` schema, the Redis per-group key move and
  ACL user, telemetry, the health check with real clients, the aborted state, the RabbitMQ example's order guard
  (`Examples/`), and randomised runs (`*RandomisedTests`, 3 minutes each, checking both what nodes process and what they
  report; replay a run with `REBALANCER_RANDOMISED_SEED`, cap it with `REBALANCER_RANDOMISED_TEST_MAX_MINUTES`).
  ZooKeeper barrier tests live under `ZooKeeper/` and require a running **ZooKeeper** cluster (see [
  `tests/Rebalancer.IntegrationTests/ZooKeeper/Helpers/ZkHelper.cs`](tests/Rebalancer.IntegrationTests/ZooKeeper/Helpers/ZkHelper.cs)).
  `ZooKeeper/DisconnectionTests` and `ZooKeeper/NetworkFaultTests` (a partitioned or crashed node, slow lossy links, and
  the loss of a follower, the leader or the quorum) pause that cluster's containers or cut one node off through a local
  TCP proxy; they run alone, and are skipped when the containers below are not running. The network-fault tests check
  what nodes actually process: no resource is ever processed by two nodes at once.

A local 3-node ZooKeeper cluster on `localhost:2181-2183`, as the ZooKeeper tests expect (remove it with
`docker rm -f rbr-it-zk1 rbr-it-zk2 rbr-it-zk3 && docker network rm rbr-it-zk`):

```bash
docker network create rbr-it-zk
SERVERS="server.1=rbr-it-zk1:2888:3888;2181 server.2=rbr-it-zk2:2888:3888;2181 server.3=rbr-it-zk3:2888:3888;2181"
for i in 1 2 3; do
  docker run -d --name rbr-it-zk$i --hostname rbr-it-zk$i --network rbr-it-zk -p 218$i:2181 \
    -e ZOO_MY_ID=$i -e "ZOO_SERVERS=$SERVERS" zookeeper:3.8
done
```

The randomised ZooKeeper tests run 2–8 hours each (about 46 hours in total). Set
`REBALANCER_RANDOMISED_TEST_MAX_MINUTES` (e.g. `2`) to cap each test and run the suite as a smoke test.

### Repository layout

| Folder                   | Contents                                                                                                                                                                                               |
|--------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| [`src/`](src/)           | Library projects (`Rebalancer.Core`, backends, `Rebalancer.Extensions.DependencyInjection`, `Rebalancer.Extensions.Diagnostics.HealthChecks`).                                                         |
| [`examples/`](examples/) | RabbitMQ examples: ordered consumer group with Rebalancer (`Rebalancer.RabbitMq.QuorumQueuesExample`, `Rebalancer.RabbitMq.Tools`) and with super streams (`Rebalancer.RabbitMq.SuperStreamsExample`). |
| [`tests/`](tests/)       | `Rebalancer.UnitTests`, `Rebalancer.IntegrationTests`.                                                                                                                                                 |
