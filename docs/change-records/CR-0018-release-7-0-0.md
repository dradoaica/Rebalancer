---
id: CR-0018
status: Implemented
date: 2026-11-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28; reconfirmed after the independent review, 2026-11-28)
risk: "High"
change-type: "Normal"
requested-by: "dradoaica"
planned-window: "Library release 7.0.0, after approval"
depends-on: [ "ADR-0044", "ADR-0045", "ADR-0046", "ADR-0047", "ADR-0048", "PRB-0013", "TM-0002", "TM-0003", "CR-0017" ]
---

# Change record: Rebalancer 7.0.0 – removals, nullable annotations, sticky allocation, Redis hash fields, Unicode names

## Summary

Releases 7.0.0 of all eight packages, a major release. Removed: the providers' blocking `GetAssignedResources(CancellationToken)` (deprecated in 6.1, `RBR0038`) and `ClientState.NoProvider` (ADR-0045). Every package carries nullable annotations, enforced by the build (ADR-0044). The lease-based coordinator keeps resources where they were as far as the even split allows (ADR-0046, option A). Redis client records are one hash field per attribute, so a Redis group upgrades all its nodes at once (ADR-0047). New SQL Server databases store names as `NVARCHAR`, with an optional upgrade script for existing ones (ADR-0048). Resource names with commas survive the SQL Server and PostgreSQL client records (PRB-0013). Release notes: `docs/release-notes/7.0.0.md`; migration guide: `docs/release-notes/migrating-to-7.0.md`. Risk is High because of the Redis upgrade constraint (a mixed 6.x / 7.0 Redis group stops coordinating until every node runs 7.0) and the breadth of the nullable change.

## Motivation / drivers

- ADR-0044 to ADR-0048, accepted by dradoaica on 2026-11-28 (`9a698b9`), targeting 7.0 directly (no 6.2).
- PRB-0013, found while drafting ADR-0048.

## Scope

**In scope** (branch `agent/v7.0`, one commit per item; ADR-0044 one commit per package):

- **ADR-0045 (Tier 1)** `d28178c`: the three `GetAssignedResources(CancellationToken)` overloads and `LeaseCoordinatedProvider`'s blocking wait removed; `ClientState.NoProvider` removed, the other values explicit and unchanged (1–5); the health check's `NoProvider` case removed. Tests: `PublicApiContractTests` (`TheRemovalsOf70_AreGone_AndNothingIsDeprecated`, `ClientState_KeepsItsValues_WithoutNoProvider`); `AbortedStateTests` use `WaitForAssignmentAsync`.
- **PRB-0013 (Tier 3)** `a4705eb`: `ResourceListText` writes the 6.x comma form unless a name contains a comma (or the joined text would read as JSON), JSON otherwise; reads both. Tests: `ResourceListTextTests` (12), `SqlServerResourceNameTests` and `PostgreSqlResourceNameTests` (fail on 6.1).
- **ADR-0046, option A (Tier 2 behaviour within ADR-0046)** `8e1df77`: `StickyAllocation` replaces the contiguous split; the coordinator passes what each node held (records with `ResourcesGranted`, plus its own share). Option B (cooperative protocol) is not implemented: its condition, a user story showing the cost of full restarts, is not met. Tests: `StickyAllocationTests` (2,000 random cases: balanced, every resource once, kept where possible; join, leave, duplicate claims). `docs/tlaplus/README.md`: the specs' "any even split" covers it.
- **ADR-0048 (Tier 1, schema)** `20be154`: `RebalancerTables.sql` with `NVARCHAR(100)` groups and `NVARCHAR(350)` resource names (900-byte key), `NVarChar` parameters; `db/sqlserver/upgrade/7.0-unicode-names.sql` and `-rollback.sql`. Tests: `SqlServerSchemaTests` (350-character limit, Unicode names distinct and unchanged, upgrade from the 6.0 and 6.1 shapes, rollback refusing a lossy name), `SqlServerResourceNameTests.UnicodeGroupAndResourceNames_ReachTheirNodesUnchanged`.
- **ADR-0047 (Tier 1, stored format)** `12b53ff`: `RedisClientRecord` (five fields per record), the record scripts without JSON, the live-6.x guard in `GetActiveClientsAsync`, 6.x record expiry, the 2.x migration removed. Tests: `RedisClientRecordTests` (layout, guard, 6.x expiry, the per-group ACL user), `RedisNetworkFaultTests`.
- **ADR-0044 (Tier 1, annotations)** `c4ab1fb`, `2257a19`, `0d2fb7e`, `881901e`, `ee1a34a`, `6bbe1e9`, `55bc715`: each commit lists its package's inventory. `src/Directory.Build.props` enables nullable and makes nullable warnings errors; no `#nullable disable` in `src/`. Test: `PublicApiContractTests.EveryPublicReferenceTypedPosition_CarriesANullableAnnotation` (fails with one package unannotated; checked with Core and Redis).
- **JetBrains inspection (Tier 3)** `ba0fdbc`: `jb inspectcode` at severity WARNING, 84 warnings before, 12 after. Fixed: culture-sensitive string ordering (ordinal in the lease and ZooKeeper coordinators, so the order of unassigned resources no longer depends on a node's culture) and timestamps (invariant culture); checks the annotations made redundant or wrong (`MicrosoftRebalancerLogger(ILogger?)`, the transient-error detectors take `Exception?`); a doc reference and a cast; the example tool's RBR parameters as the 7.0 tables. Left: 12 `UnusedAutoPropertyAccessor.Global` on records a serializer reads.
- **Log timestamps (Tier 3, after the reviewed commit)**: the console and Microsoft loggers, the test loggers and the example tool write `HH:mm:ss,fff` (24-hour) instead of `hh:mm:ss,fff` (12-hour without AM/PM), as dradoaica decided in session 2026-11-28.
- Version 7.0.0; release notes, migration guide, README, baseline, overview, CONTRIBUTING, traceability matrix; TM-0003 revision 8 (accepted by dradoaica, 2026-11-28).

**Out of scope:** ADR-0046 option B (cooperative rebalancing protocol); converting existing SQL Server databases (an operator's choice, script provided); TLC runs (see Preconditions).

## Decisions taken during the change

- **PRB-0013 encoding keeps the 6.x form** where it is exact, so mixed 6.1 / 7.0 SQL Server and PostgreSQL groups keep working during the upgrade; a name with a comma reaches a 6.1 node split until every node runs 7.0.
- **ADR-0047's guard** refuses while the group has a 6.x record that is `Waiting` or `Active`, however old (independent review, finding 1: a first version counted only records kept alive within the keep-alive expiry, so a 6.x node paused for longer could resume with its grant while 7.0 nodes held its resources). The coordinator now expires old records before it reads the clients (all backends), so a crashed 6.x node's record stops blocking after the retention; an operator can delete it sooner. Tests: `RedisClientRecordTests.AnUnstopped6xRecord_MakesTheCoordinatorRefuseTheGroup_UntilItIsExpired`, `ClientRecordExpiryTests.TheCoordinator_ExpiresOldRecords_BeforeItReadsTheClients` (fails on the old order).
- **The 2.x client migration is removed** (ADR-0047 left it open): an all-at-once upgrade means no 2.x node is in a 7.0 group.
- **Deviation from ADR-0048** (independent review, finding 3; chosen by dradoaica in session 2026-11-28 over making the conversion mandatory): the parameters are not always `NVarChar`. Measured on SQL Server 2022 CU14, 6.1 tables (`VARCHAR`, `SQL_Latin1_General_CP1_CI_AS`), 2,000 groups × 6 nodes: an `nvarchar` parameter makes the group read 84 logical reads instead of 3, and the lease row read 362 (a scan) instead of 2 (a seek); the lease `UPDATE` would scan `RBR.ResourceGroups` under update locks. `NameColumns` reads the type of `RBR.ResourceGroups.ResourceGroup` once per provider (through the nodes' role: `SqlServerLeastPrivilegeTests`) and the three services send `VarChar` to 6.x tables, `NVarChar` to converted ones. A node started before the conversion keeps `VarChar` until restarted (migration guide).
- **ADR-0044 findings** (code that dereferenced a null the annotations exposed), fixed as behaviour changes of this major release:
    - a custom `ILeaseService` answering `Granted` / `Denied` without a lease: `RebalancerException` instead of `NullReferenceException`;
    - `ZooKeeperProvider.GetAssignedResources()` before `StartAsync`: `NotStarted` instead of `NullReferenceException` (`ZooKeeperProviderStateTests`, fails on 6.1);
    - Redis `RedisHash.Decode` of a stored JSON `null`: `JsonSerializationException` instead of returning null to a caller that dereferenced it;
    - a ZooKeeper call without a session: `InvalidOperationException` instead of `NullReferenceException` (neither is caught specifically).
- **ADR-0044 defaults:** `AssignedResources.Resources` starts as an empty list and the lease DTOs' `ResourceGroup` as `""` (were null); the ZooKeeper types `StopPhaseResult`, `ResourcesZnode`, `ClientsZnode` and `ResourceAssignment` likewise (independent review, finding 9); a Redis resource entry without a name is still skipped.

## Impact assessment

| Area                  | Impact |
|-----------------------|--------|
| Users / customers     | Compile errors where removed members are used; new nullable warnings for annotated hosts; resources move less at rebalances (which node gets which resource differs from 6.x). |
| Services / components | Redis: a group must not mix 6.x and 7.0 nodes (the 7.0 coordinator refuses while a 6.x node is live). SQL Server / PostgreSQL / ZooKeeper: node-by-node upgrade. |
| Data / schema         | Redis: new client-record format in the same keys (6.x records expire). SQL Server: new databases `NVARCHAR`; existing ones optional upgrade (schema owner, one transaction) and rollback. PostgreSQL: none. |
| Security              | TM-0003 revision 8 (accepted 2026-11-28, with its corrections after the independent review): no new key; the record scripts add `HEXISTS` and `HMGET`, both in the `+@read` the documented per-group user has; the 2.x hash no longer read; a planted 6.x record that is not stopped can block coordination for up to the retention (a writer who could already delete records, D4). TM-0002: the upgrade script runs as the schema owner; nodes need no new grant and read the name columns' type through their role (`SqlServerLeastPrivilegeTests`). |
| Operations            | Redis upgrade window: stop all 6.x nodes of a group before starting 7.0 ones. Releasing: `gh release create v7.0.0`. |

## Preconditions

- [x] Decision records on `main`: ADR-0044–ADR-0048 Accepted (2026-11-28, `9a698b9`).
- [x] TM-0003 revision 8 accepted by dradoaica (in session 2026-11-28).
- [x] TM-0002 reviewed for ADR-0048 (no revision needed): the upgrade and rollback scripts change column types under the schema owner; the nodes' role keeps its grants (`SqlServerLeastPrivilegeTests`, final run below).
- [x] PRB-0009 seed (`REBALANCER_RANDOMISED_SEED=1196549739`) replayed on the ADR-0047 code: 5/5 runs, each on Redis 7.0 and Valkey 8.1.11, no overlap (2026-11-28). Again on the final code (`0c70fc1`): 5/5.
- [x] Redis integration suites after ADR-0047: 61/61; after the Redis annotations (`ee1a34a`): 63/63, network-fault tests included (2026-11-28).
- [x] Build: no warning, nullable warnings as errors (`src/Directory.Build.props`), 2026-11-28.
- [x] Unit tests: 171/171 on the final code (`0c70fc1`; 6.1.0: 147), 2026-11-28.
- [x] Integration tests, all but ZooKeeper: **126/126**, 20.9 min, on `5c27b59` (6.1.0: 119; added the PRB-0013, ADR-0047 and ADR-0048 tests); on the final code (`6538435`): **126/126**, 18.4 min, all four network-fault tests included (2026-11-28). After the review fixes (`50e655e`: the coordinator expires records before it reads clients, the SQL Server parameter types): **126/126**, 18.4 min. `0c70fc1` changes only the ZooKeeper data types, a ZooKeeper test and the rollback's message, covered by the unit tests, the SQL Server schema and least-privilege tests (5/5) and the ZooKeeper smoke below.
- [x] ZooKeeper smoke classes (`SingleClientTests`, `AclTests`, `BarrierOwnershipTests`, `ZooKeeperTelemetryTests`), the README's three-node ensemble: **18/18** on 3.8.8 (44 s) and on 3.9.7 (45 s), on `5c27b59`. On the final code (`6538435`): 3.9.7 **18/18**; 3.8.8 **17/18** in the first run, directly after the integration run, then **18/18** in six runs in a row. The failing test's name was not captured (the run's output was filtered to the totals); see Known risks. On `50e655e` 3.9.7 failed once more, captured: `ZooKeeperTelemetryTests.TwoNodes_EmitElectionRebalanceAndAssignments(GlobalBarrier)`, "no completed rebalance was recorded". Cause: the test stopped the clients as soon as both held resources, before the coordinator recorded the rebalance, which then counted as cancelled; the same test fails on 6.1.0 too (3 of 50 runs), so it is not a 7.0 regression. Fixed in the test (`0c70fc1`: it also waits for the completed rebalance): 50 of 50 runs on 3.9.7; the smoke on `0c70fc1`: **18/18** on 3.8.8 and on 3.9.7.
- [x] Public API against 6.1.0, every public type and member of the eight assemblies listed from metadata (2026-11-28): removed `ClientState.NoProvider` and the three `GetAssignedResources(CancellationToken)`; nothing else added, removed or changed (the nullable annotations do not change signatures).
- [x] Packages: `dotnet pack` gives the eight packages at 7.0.0, depending on each other at 7.0.0; third-party dependencies identical to 6.1.0's (2026-11-28).
- [x] Dependency scan: "No vulnerable packages." (2026-11-28).
- [x] Mixed group, 6.1.0 (tag `v6.1.0`) and 7.0.0 (`5c27b59`) SQL Server nodes as separate processes (2026-11-28; throwaway harness outside the repository; resources `r1`–`r4`, lease 5 s, heartbeat 1 s). Five scenarios, each on the **6.1 schema** (`VARCHAR`) and on the 6.1 schema **converted by `7.0-unicode-names.sql`** (`NVARCHAR`, checked from `INFORMATION_SCHEMA`); no resource held by two nodes at any time in any of the ten runs (checked from the logs):
    - **together:** one node `r1,r2`, the other `r3,r4`; both stopped reporting `Stopped`.
    - **6.1 joins a running 7.0 node:** the 7.0 coordinator kept `r1,r2` and handed over `r3,r4` (ADR-0046); all four back when 6.1 stopped. **7.0 joins a running 6.1 node:** the same with the 6.1 coordinator's split.
    - **6.1 killed (`SIGKILL`):** 7.0 took all four 5.9–6.0 s later. **7.0 killed:** 6.1 took all four 5.1–5.2 s later.
    - Again on the final code (`0c70fc1`, whose 7.0 nodes send `VarChar` parameters to the 6.1 tables, ADR-0048 deviation): the same ten runs, no overlap.
- [x] Redis, a 6.1.0 and a 7.0.0 node in one group (redis:7.0, 2026-11-28), both orders; no resource held by both:
    - **6.1 first, 7.0 joins:** the 6.1 coordinator failed on every tick reading the 7.0 fields ("Cannot deserialize the current JSON array … into type `Client`"), stopped its handlers and restarted every 2 s; the 7.0 node, a follower, was never granted anything. When 6.1 stopped, 7.0 took all four 1.5 s later.
    - **7.0 first, 6.1 joins:** the 7.0 coordinator refused ("… has live client records of Rebalancer 6.x (…) …"), stopped its handlers and restarted every 2 s; the 6.1 node was never granted anything. When 6.1 stopped, 7.0 took all four 2.0 s later.
    - Both client hashes empty after the clean stops. The first case is not ADR-0047's guard but has its effect; the migration guide describes both, and the rollback step (delete the client hash) follows from it.
- [x] TLC: **N/A**, accepted by dradoaica (in session 2026-11-28): ADR-0046 option A changes only which even split the coordinator picks, which the specs leave open ("any even split", `docs/tlaplus/README.md`); ADR-0047 changes the record encoding, not the protocol steps; no other item touches the protocol.
- [x] JetBrains inspection: see Scope (`ba0fdbc`).
- [x] Independent review (pre-MR gate, Tier 1), 2026-11-28:
    - **Reviewer:** Claude Opus 5.5 (most capable class), subagent, independent-reviewer persona, briefed with the diff, the governing records and the acceptance criteria only; read-only worktrees at `cbdc373`, `50e655e` and `7eb731b`.
    - **Given:** `origin/main..agent/v7.0`; ADR-0044 to ADR-0048, PRB-0013, TM-0002, TM-0003, this record, `docs/tlaplus/README.md`, the release notes and migration guide.
    - **Re-checks:** 2 (the limit).
    - **Fixed:** first pass (0 High, 3 Medium, 6 Low): F1 a paused 6.x Redis node could get past the mixed-version guard (Medium); F2 PRB-0013's "not safety" claim and the mixed-group comma caveats (Medium); F3 `NVarChar` parameters against unconverted `VARCHAR` tables (Medium, measured, fixed by detection, a deviation from ADR-0048 chosen by dradoaica); F4 the rollback's loss check (Low); F5 the custom `IClientService` requirement (Low); F6 duplicate resources (Low, also in 6.x); F7 an undefined state reported Healthy (Low); F8 TM-0003's "no new command" (Low); F9 undocumented defaults (Low). Re-check 1: F4 and F8 partly fixed, then fixed; N1 ZooKeeper annotations vs DataContract deserialization (Low); N2 stale test evidence (Medium): the suites were rerun on the final code and recorded here. Re-check 2: all fixed, no new findings.
    - **Open:** none. N3 (Low, governance: this record was approved before the review, which led to code changes) closed: dradoaica reconfirmed the approval after the review (in session 2026-11-28).
    - **Not checked by the reviewer:** integration and ZooKeeper suites, Docker, the mixed-version rehearsals and the measurements (results recorded above, not reproduced); TLC; whether the human approvals recorded in commits are genuine.

## Known risks

- **The ZooKeeper smoke failure** (accepted by dradoaica as unexplained, in session 2026-11-28): since explained and fixed, a race in `ZooKeeperTelemetryTests` present in 6.1.0 too (see Preconditions); no library change.

- **A mixed Redis group stops coordinating** until every 6.x node is stopped (by design, ADR-0047): a rolling upgrade of a Redis group is an outage of its coordination for its duration, not a split assignment. The migration guide says so first.
- **Custom `IZooKeeperService` / `IClientService` implementations** get nullable warnings (CS8767) where the interfaces now accept null; no behaviour change.

## Implementation plan

1. Code, tests, docs and version 7.0.0 on `agent/v7.0`.
2. Complete the preconditions; record the results here.
3. A human reviews, approves and merges into `main` (squash). The merge publishes nothing (ADR-0041).
4. A human publishes the GitHub release:
   `gh release create v7.0.0 --target <full 40-character SHA of the merged commit> --title 7.0.0 --notes-file docs/release-notes/7.0.0.md`; `release.yml` checks the tag, runs every suite of `tests.yml` and publishes the eight packages.

## Validation plan

- On the merge: "Tests" succeeds, the ZooKeeper smoke job included.
- On the release: "Release Packages" runs `version`, `tests` and `release`, and pushes the eight packages at 7.0.0.

## Rollback plan

- Packages: hosts pin 6.1.0 again; nothing is unlisted.
- Redis: stop every 7.0 node of the group, delete `RBR:Clients:{group}` (only client records; every node registers again when it starts), then start the 6.1 nodes. 6.1 reads each field of that hash as a JSON record, so it must not find 7.0 fields there; what 6.1 does with them is not verified.
- SQL Server: `db/sqlserver/upgrade/7.0-unicode-names-rollback.sql` if the conversion ran (refuses while a name cannot be kept as `VARCHAR`).

## Communications

- Release notes and migration guide on the GitHub release; the README links both.

## Approvals

| Role         | Name      | Date       |
|--------------|-----------|------------|
| Change owner | dradoaica | 2026-11-28 |

## Post-implementation

- **Actual outcome (2026-11-28 UTC):**
    - dradoaica squash-merged `agent/v7.0` into `main` as `dd2015d` (its tree identical to the branch's final commit `c643c2d`, no CI-skip marker) and pushed it. The push started "Tests" only; no "Release Packages" run (ADR-0041).
    - "Tests" on `dd2015d` succeeded, 21:53:55–22:15:35 UTC (https://github.com/dradoaica/Rebalancer/actions/runs/46193903763): unit tests 171/171, "No vulnerable packages.", integration tests without ZooKeeper 126/126 in 19.6 min; `zookeeper-smoke` 18/18 in 52.1 s (optional on pushes).
    - dradoaica published the GitHub release `v7.0.0` on `dd2015d9ee403e14e5baffa0e8f1165ef6812864`, 22:33:32 UTC (https://github.com/dradoaica/Rebalancer/releases/tag/v7.0.0), with the full SHA. "Release Packages" ran on the `release` event (https://github.com/dradoaica/Rebalancer/actions/runs/46197258126), 22:33:34–22:54:48 UTC: `version` (tag matches 7.0.0), `tests / tests` (unit 171/171, "No vulnerable packages.", integration 126/126 in 18.9 min), `tests / zookeeper-smoke` (18/18 in 45.5 s, required), then `release` pushed all eight packages at 7.0.0: `Rebalancer.Core`, `Rebalancer.LeaseCoordination`, `Rebalancer.SqlServer`, `Rebalancer.PostgreSql`, `Rebalancer.Redis`, `Rebalancer.ZooKeeper`, `Rebalancer.Extensions.DependencyInjection`, `Rebalancer.Extensions.Diagnostics.HealthChecks`. The feed lists 7.0.0, 6.1.0 and 6.0.0 for each; nothing was deleted (Rollback plan).
    - Both validation checks are met.
- **Known risks:** the mixed Redis group (by design, documented first in the migration guide); custom `IZooKeeperService` / `IClientService` implementations get nullable warnings. The ZooKeeper smoke failure dradoaica had accepted as a risk was explained and fixed before the merge (a test race, also in 6.1.0).
- **Deviations:** from ADR-0048, the parameters follow the name columns' type (`NameColumns`), chosen by dradoaica after the independent review (finding 3); recorded under Decisions taken during the change.
- **Follow-ups:** PRB-0013 closes with this release.
    - PRB-0013 closure review (dradoaica): done, closed 2026-11-29 (`140e903`).
    - `zookeeper-smoke` required on pushes too (ADR-0041: after three green runs in a row): green on the 6.1.0 push and release, the 7.0.0 push and release: done in `a954ebc` (ADR-0041).

## Sources

- ADRs: `docs/adrs/0044-nullable-annotations-on-the-public-api.md`, `docs/adrs/0045-remove-the-blocking-wait-and-clientstate-noprovider-in-7-0.md`, `docs/adrs/0046-cooperative-rebalancing-for-the-lease-based-backends.md`, `docs/adrs/0047-redis-client-records-as-native-hash-fields.md`, `docs/adrs/0048-unicode-group-and-resource-names-on-sql-server.md` (Accepted, Decision Outcome)
- Problem record: `docs/problem-records/PRB-0013-resource-names-with-commas-are-split.md`
- Threat models: `docs/threat-models/TM-0002-sql-server-coordination.md`, `docs/threat-models/TM-0003-redis-coordination.md` (revision 8, accepted 2026-11-28)
- Previous release: `docs/change-records/CR-0017-release-6-1-0.md`
