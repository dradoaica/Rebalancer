# Rebalancer — product baseline (.NET)

**Status:** living document — scope, non-goals and baselines of the current repository. Releases: the
[README](../../README.md#documentation) (release notes and migration guides) and the
[traceability matrix](../traceability-matrix.md#change-records-releases) (change records).  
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
- Releases, with what each changed and how to upgrade: the [README](../../README.md#documentation) and
  [`docs/release-notes/`](../release-notes/); change records per release: the
  [traceability matrix](../traceability-matrix.md#change-records-releases).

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

Later releases (5.0.0 onward) are listed in the [README](../../README.md#documentation); no roadmap beyond them is
recorded here.
