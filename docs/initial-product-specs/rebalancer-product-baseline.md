# Rebalancer — product baseline (.NET)

**Status:** living document — v1 as-built plus v2 planning pointers.  
**See also:** [traceability matrix](../traceability-matrix.md), [ADRs](../adrs/), [user stories](../user-stories/).

## Repository layout

| Area      | Path                                                                                                                                                       |
|-----------|------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Libraries | `src/Rebalancer.*` (Core, LeaseCoordination, SqlServer, PostgreSql, Redis, ZooKeeper, Extensions.DependencyInjection, Extensions.Diagnostics.HealthChecks) |
| Examples  | `examples/Rebalancer.RabbitMq.QuorumQueuesExample`, `examples/Rebalancer.RabbitMq.Tools`, `examples/Rebalancer.RabbitMq.SuperStreamsExample`               |
| Tests     | `tests/Rebalancer.UnitTests`, `tests/Rebalancer.IntegrationTests`                                                                                          |

## Product intent

Rebalancer is a **.NET library** for **Kafka-style consumer groups** over arbitrary resource identifiers (queues, files,
buckets, etc.): a **coordinator** assigns resources to **participating nodes**; nodes react via callbacks when
assignments change. Coordination state lives in a pluggable **backend** (SQL Server, PostgreSQL, Redis, or ZooKeeper in
this repository).

## In scope (current repository)

- `Rebalancer.Core` — public `RebalancerClient`, `IRebalancerProvider`, `ClientOptions`, logging abstraction.
- `Rebalancer.LeaseCoordination`, `Rebalancer.SqlServer`, `Rebalancer.Redis`, `Rebalancer.PostgreSql` — shared
  coordinator/follower + lease + store pattern; the backend packages provide their store-specific services.
- `Rebalancer.ZooKeeper` — leader election, `ResourceBarrier` / `GlobalBarrier` modes.
- `Rebalancer.Extensions.DependencyInjection` (ADR-0005), `Rebalancer.Extensions.Diagnostics.HealthChecks` (ADR-0023).
- Examples: an ordered consumer group on RabbitMQ with Rebalancer, quorum queues and SQL Server
  (`examples/Rebalancer.RabbitMq.QuorumQueuesExample`, US-0022), and the same scenario with super streams and no
  Rebalancer (`examples/Rebalancer.RabbitMq.SuperStreamsExample`,
  US-0023); [guide](../guides/rabbitmq-ordered-consumer-groups.md) on when to choose which.
- Tooling: RabbitMQ CLI (`examples/Rebalancer.RabbitMq.Tools`).
- Tests: **`tests/Rebalancer.IntegrationTests`** — SQL Server, PostgreSQL, Redis and Valkey integration tests use
  Testcontainers (**Docker**); the ZooKeeper barrier and randomized suites under `ZooKeeper/` require a live ensemble.
  The suites cover assignment safety, paused nodes, network faults, randomized runs, backend-specific schema / ACL
  behavior, telemetry and health checks. **`tests/Rebalancer.UnitTests`** — DI registration, provider lifecycle, API
  contract, lease decisions, record expiry, coordinator demotion and lease guard, unresponsive followers, ZooKeeper
  barriers, client state and assignment delay; no external services.
  See [US-0010](../user-stories/US-0010-zookeeper-tests-uphold-assignment-safety.md),
  [US-0012](../user-stories/US-0012-register-rebalancer-with-dependency-injection.md), and
  [US-0013](../user-stories/US-0013-cross-backend-assignment-safety-tests.md).

## Out of scope (explicit non-goals for this repo today)

- Other language ports (other languages would need their own implementation of the protocol; this repo is .NET).
- etcd / Consul backends (mentioned in product vision, not implemented here).
- Guaranteed exactly-once message processing (hosts must design idempotency).
- Production RabbitMQ or SQL topology in the sample projects (samples are illustrative).

## Versioning and compatibility

- **SemVer** for NuGet packages when published; breaking public API or behavior changes require a **major** bump and,
  per governance, a **superseding ADR** or new ADR plus change record.
- [ADR 0005](../adrs/0005-dependency-injection-for-provider-registration-v2.md) is **accepted**;
  `Rebalancer.Extensions.DependencyInjection` is the recommended host registration path
  ([US-0012](../user-stories/US-0012-register-rebalancer-with-dependency-injection.md)). The static `Providers` registry
  was removed in 3.0; without DI, pass the provider to `RebalancerClient`
  ([ADR-0013](../adrs/0013-explicit-providers-only-remove-static-registry.md), [US-0015](../user-stories/US-0015-supply-provider-explicitly-to-rebalancer-client.md)).
- Current release: **7.0.1** (dependency updates on the .NET 10 line, CR-0019; [release notes](../release-notes/7.0.1.md)).
  Previous: **7.0.0** (the blocking wait and `ClientState.NoProvider` removed, ADR-0045; nullable annotations, ADR-0044; sticky allocation, ADR-0046 option A; Redis client records as hash fields, ADR-0047; Unicode names on SQL Server, ADR-0048; resource names with commas, PRB-0013; CR-0018; [release notes](../release-notes/7.0.0.md), [migration guide](../release-notes/migrating-to-7.0.md)).
  Previous: **6.1.0** (three fixes in the lease coordination, PRB-0010, PRB-0011, PRB-0012; async client API,
  ADR-0038; hosted client, ADR-0039; SQL Server client records clustered by group, ADR-0043; packages published from
  GitHub releases, ADR-0041; CR-0017; [release notes](../release-notes/6.1.0.md)), **6.0.0** (Redis writes as server-side scripts, ADR-0037, PRB-0009; the types deprecated in 5.2 internal,
  ADR-0034; CR-0016; [migration guide](../release-notes/migrating-to-6.0.md)), **5.2.0** (Redis grants one record at a time, PRB-0009 / ADR-0036; tests and a dependency scan gate every
  release, ADR-0035; types deprecated for 6.0, ADR-0034; CR-0015), **5.1.0** (fixes from the 5.0 review: fencing
  token in SQL Server / PostgreSQL keep-alives, the SQL Server lease time after the lock wait, the PostgreSQL stall
  bound when assigning, `RecreateClientAsync`; CR-0014), **5.0.0** (all packages target `net10.0` and require .NET 10
  or later; PostgreSQL and Valkey support; SQL Server, PostgreSQL and Redis share `Rebalancer.LeaseCoordination`;
  SQL Server / Redis service types moved namespaces; the shipped SQL Server schema removes the client-to-group foreign
  key, with an optional step for existing databases;
  [ADR-0029](../adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md),
  [ADR-0032](../adrs/0032-no-foreign-key-from-client-records-to-resource-groups.md), [ADR-0033](../adrs/0033-target-net-10-only.md),
  [migration guide](../release-notes/migrating-to-5.0.md), CR-0013), **4.3.2** (`Stopped` state after
  `StopAsync`, `OnAssignmentDelay` per assignment; PRB-0006, PRB-0007, CR-0012), **4.3.1** (SQL Server / Redis
  `StopAsync` raises `OnUnassignment`), **4.3.0**
  (coordination safety fixes found with TLA+, ADR-0026..0028), **4.2.1** (security patch: CVE-2026-84008 in a SQL
  Server dependency, ADR-0025), **4.2.0** (Aborted state on SQL Server / Redis, health-check and Redis fixes), **4.1.0**
  (metrics, traces, health check), **4.0.0** (breaking for Redis provisioning only: per-group
  keys, [ADR-0020](../adrs/0020-per-group-redis-leases-and-resources.md), [migration guide](../release-notes/migrating-to-4.0.md)).
  Release history and change records: [`docs/release-notes/`](../release-notes/), [
  `docs/change-records/`](../change-records/).

## Security baseline

- Connection strings, Redis, ZooKeeper, and RabbitMQ credentials are **host-supplied**; use secret stores and
  least-privilege identities.
- ZooKeeper paths may hold assignment metadata — use **ACLs** and private networks. Credentials or an explicit ACL are
  required since 3.0 (ADR-0011); operator-created znodes: runbook in `src/Rebalancer.ZooKeeper/README.md`.
- SQL Server: role `rebalancer_node` in `db/sqlserver/RebalancerLeastPrivilege.sql`. PostgreSQL: role
  `rebalancer_node` in `db/postgresql/RebalancerLeastPrivilege.sql`. Redis: one ACL user per group, no shared keys
  (4.0); it also needs `+eval +evalsha` since 6.0 (ADR-0037).
- Threat models: [`docs/threat-models/`](../threat-models/) (TM-0001 ZooKeeper, TM-0002 SQL Server, TM-0003 Redis,
  TM-0004 PostgreSQL).

## Roadmap themes (v2)

1. **DI-first registration** — shipped: ADR 0005, US-0012, `Rebalancer.Extensions.DependencyInjection`.
2. **Assignment-safety tests for SQL Server, PostgreSQL and Redis** — shipped: US-0013,
   `tests/Rebalancer.IntegrationTests` (Docker).
3. **4.1.0** — metrics and traces (ADR-0022), health check package (ADR-0023), randomised SQL Server / Redis tests.
4. **5.0.0** — shared lease coordination (ADR-0029), PostgreSQL backend (ADR-0030), Valkey (ADR-0031), .NET 10
   (ADR-0033).
5. **5.1.0** — fixes from the 5.0 review (CR-0014).
6. **5.2.0** — Redis grants one record at a time (ADR-0036), CI gates (ADR-0035), deprecations for 6.0 (ADR-0034).
7. **6.0.0** — Redis writes as server-side scripts (ADR-0037), the deprecated types internal (ADR-0034).
8. **6.1.0** (CR-0017) — PRB-0010, PRB-0011 and PRB-0012 fixed; async client API (ADR-0038); hosted client
   (ADR-0039); SQL Server client records clustered by group (ADR-0043, superseding ADR-0040); publishing from GitHub
   releases (ADR-0041); the ZooKeeper client library kept with revisit triggers (ADR-0042, TM-0001 revision 4).
9. **7.0.0** (CR-0018) — the blocking wait and `ClientState.NoProvider` removed (ADR-0045); nullable annotations (ADR-0044); sticky allocation (ADR-0046, option A); Redis client records as hash fields (ADR-0047); Unicode names on SQL Server (ADR-0048); PRB-0013 fixed.
