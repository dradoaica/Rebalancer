---
id: CR-0017
status: Implemented
date: 2026-11-28
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
risk: "Medium"
change-type: "Normal"
requested-by: "dradoaica"
planned-window: "Library release 6.1.0, after approval"
depends-on: [ "ADR-0038", "ADR-0039", "ADR-0043", "ADR-0041", "ADR-0042", "PRB-0010", "PRB-0011", "PRB-0012", "TM-0001", "CR-0016" ]
---

# Change record: Rebalancer 6.1.0 – three coordination fixes, async client API, hosted client, release gating

## Summary

Releases 6.1.0 of all eight packages, a minor release. Three fixes in the shared lease coordination (SQL Server,
PostgreSQL, Redis): handlers stopped by the error path could start afterwards and keep running (PRB-0010); a
rebalance waited at least 5 s whatever the heartbeat (PRB-0011); a follower slow to record `Active` could pass the stop
barrier (PRB-0012, found in this change's independent review). Additions: the async client API (ADR-0038), a hosted
client for the Generic Host (ADR-0039), SQL Server client records stored by resource group (ADR-0043, superseding
ADR-0040; optional upgrade for existing databases), and publishing only from GitHub releases after every test suite (ADR-0041). ADR-0042
keeps the ZooKeeper client library with revisit triggers (TM-0001 revision 4); it has no code. Release notes:
`docs/release-notes/6.1.0.md`. Nothing is removed. No stored record, key, message or format changes; the coordinator's
barrier accepts a stop under a stricter condition (PRB-0012), and new SQL Server databases get the clustered shape of
ADR-0043 (optional for existing ones).

## Motivation / drivers

- PRB-0010 (a safety defect on the error path) and PRB-0011 (latency), both found in the 6.0.0 review of 2026-11-28;
  PRB-0012 (a safety defect the PRB-0011 fix made reachable), found by this change's independent review.
- ADR-0038 to ADR-0042, accepted by dradoaica on 2026-11-28 from the same review.

## Scope

**In scope** (branch `agent/v6.1`, one commit per item):

- **PRB-0012 (Tier 3):** the stop barrier also requires a keep-alive after the stop request (independent review,
  finding 2). Tests: `SlowActivationBarrierTests`; `Ticking` followers in the coordinator tests' fakes.
- **PRB-0010, PRB-0011 (Tier 3):** `LeaseCoordinatedProvider` waits for the role task (the one that starts handlers)
  before the error path stops them, not for the leadership task (review finding 3); the coordinator checks its stop barrier once per tick (heartbeat / 2.5, at most 5 s); one
  `Roles/LocalActivity.cs` stops the handlers for every path (seven copies before). Tests: `ErrorPathStopOrderTests`,
  `BarrierPollIntervalTests` (both fail on 6.0.0).
- **ADR-0038 (Tier 1):** `RebalancerClient` gains `IAsyncDisposable`, `WaitForAssignmentAsync`,
  `AddOnAssignmentHandler`, `AddOnUnassignmentHandler`; `StartAsync` checks its arguments; `[Obsolete]` (RBR0038) on
  the providers' `GetAssignedResources(CancellationToken)`. A handler that ends because its own token was cancelled is
  not an error (a choice made while implementing; the ADR leaves it open). **Deviation:** an empty group throws
  `ArgumentException` (`ArgumentException.ThrowIfNullOrEmpty`), a null one `ArgumentNullException`; the ADR names
  `ArgumentNullException` for both. Tests: `RebalancerClientAsyncApiTests` (14); `PublicApiContractTests` pins the
  additions and that the three `RBR0038` overloads are the only deprecated members.
- **ADR-0039 (Tier 1):** `AddRebalancerHostedClient<THandler>`, `IRebalancerHandler`, the hosted service; the DI
  package references `Microsoft.Extensions.Hosting.Abstractions` 10.0.14; health checks
  `AddRebalancerHostedClient(group)`. **Deviations from the ADR's sketch** (names "to be confirmed in review"): the
  health-check method is `AddRebalancerHostedClient`, not `AddRebalancerClient(group)`, which would read as the
  existing overload's check name; hosted services are registered as `IHostedService` directly, because
  `AddHostedService` with a factory keeps one registration per implementation type and would drop a second group.
  Tests: `HostedClientRegistrationTests` (6), `SqlServerHostedClientTests` (integration). The integration project
  references `Microsoft.Extensions.DependencyInjection` 10.0.14 (test only).
- **ADR-0043 (Tier 1), superseding ADR-0040:** `RebalancerTables.sql` creates `ConsumersPK` nonclustered on
  `ClientId` and `CX_Clients_ResourceGroup` clustered on `(ResourceGroup, ClientId)`; optional
  `db/sqlserver/upgrade/6.1-cluster-clients-by-resource-group.sql` (one transaction, idempotent, drops a pre-release
  `IX_Clients_ResourceGroup`) and its `-rollback.sql` (the 6.0 shape). ADR-0040's commit was dropped from the branch,
  so its index never ships. Tests: `SqlServerSchemaTests` (shipped shape; upgrade from 6.0 with rows and the
  pre-release index, twice; rollback, twice; every row kept).
- **ADR-0041 (Tier 1):** `release.yml` on a published release or a manual run with the tag, never on push; tag
  checked against `<Version>`; `tests.yml` called for the tag; a `zookeeper-smoke` job; CONTRIBUTING.md and the
  change-record template describe the release step.
- Version 6.1.0; README, baseline, matrix, PRB-0010 / PRB-0011 corrective actions, release notes.

**Out of scope:** 7.0 items (removal of RBR0038 members, cooperative rebalancing,
native Redis hash fields, Unicode SQL Server resource names); nullable annotations on the public API (no record yet).

## Decisions taken during the change

- **ADR-0040 superseded by ADR-0043** (dradoaica, in session 2026-11-28, `3bde384`). Measured while implementing
  ADR-0040 (SQL Server 2022 CU14, logical reads of the group read): at its own sizing, 120 groups of 6 nodes, the
  optimizer did not use the index (12 reads with or without it), nor with 50 nodes per group (81); it helped only
  with many small groups (12,000 rows: 162 → 15). Clustering by group read 3–4 pages at every size. The branch was
  rebuilt on `main` without ADR-0040's commit.

## Impact assessment

| Area                  | Impact                                                                                                                                                                                                                  |
|-----------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Users / customers     | Additive API. `StartAsync` throws for null / empty / negative arguments (6.0 failed later or hung). Warning RBR0038 where the blocking overload is called.                                                              |
| Services / components | Lease-based backends: the error path stops handlers after a running start; rebalances about one tick instead of 5 s with short heartbeats (more client-record reads during a barrier).                                  |
| Data / schema         | None required. New SQL Server databases store `RBR.Clients` by group; existing ones may run the optional upgrade (schema owner, one transaction, offline outside Enterprise / Azure SQL, milliseconds) or its rollback. |
| Security              | TM-0001 revision 4 (accepted): the ZooKeeper client library as a dependency risk. No new privilege; the index needs no grant for nodes.                                                                                 |
| Operations            | Releasing needs `gh release create v6.1.0`; a push to `main` publishes nothing once this merges. Mixed 6.0 / 6.1 groups work (rehearsal below).                                                                         |

## Preconditions

- [x] Decision records and threat model on `main`: ADR-0038–ADR-0042 Accepted, ADR-0035 Superseded, TM-0001
  revision 4 Accepted (2026-11-28, `f3a4bc5`, `459c241`).
- [x] ADR-0040 / ADR-0043 decided: ADR-0043 Accepted, ADR-0040 Superseded (`3bde384`).
- [x] ADR-0043 Confirmation: `SqlServerSchemaTests`, the SQL Server suites and `SqlServerLeastPrivilegeTests` pass on the
  new shape (final integration run below; again on the reformatted scripts: 5/5, 2026-11-28).
- [x] ADR-0043 measurements on the final scripts (2026-11-28, SQL Server 2022 CU14, the statements as the code sends
  them, logical reads of `RBR.Clients`; "6.0" is the shipped tables after the rollback script, "6.1" the shipped
  tables; a 6.0 table with rows after the upgrade script reads exactly as "6.1"). The zero-row expiry `DELETE` prints
  no I/O statistics, so a `SELECT COUNT(*)` with its predicate stands in for it:

  | Rows (groups × nodes) | Group read 6.0 → 6.1 | Expiry, none due | Expiry `DELETE`, rows due | Keep-alive |
  |-----------------------|---------------------:|-----------------:|--------------------------:|-----------:|
  | 720 (120 × 6)         |               12 → 3 |           15 → 6 |                   15 → 16 |      2 → 4 |
  | 12,000 (2,000 × 6)    |              162 → 3 |          165 → 6 |                  165 → 16 |      2 → 4 |
  | 6,000 (120 × 50)      |               81 → 4 |           84 → 7 |                  84 → 105 |      2 → 4 |
- [x] Formatting exception, accepted by dradoaica (in session 2026-11-28): dradoaica's Rider cleanup (`dbbd9c3`) reflowed 16 accepted ADRs and
  implemented change records (ADR-0011, ADR-0014, ADR-0020, ADR-0039, ADR-0040, ADR-0041, ADR-0043, CR-0003, CR-0006,
  CR-0010–CR-0016): line joins, list indentation, table padding. `govern_check.py --base origin/main` reports each as
  GOV-10; a word-by-word comparison (table separator rows ignored) finds no word added, removed or changed in any of
  them, against `origin/main` or the commit before the cleanup. As CR-0016 recorded for `bec3161`.
- [x] Build: no warning (2026-11-28).
- [x] Unit tests: 147/147 on the final tree, after the Rider cleanup (2026-11-28; 6.0.0: 121).
- [x] Integration tests, all but ZooKeeper, on the final code (`b66dd04`, before the formatting-only commits): **119/119**,
  20.0 min, 2026-11-28 (6.0.0: 117; added `SqlServerHostedClientTests` and the ADR-0043 schema test), all four
  network-fault tests included. After the Rider cleanup (`dbbd9c3`) and the whitespace-only T-SQL layout commit: build
  with no warning, unit tests 147/147, and the tests that run the SQL Server scripts (`SqlServerSchemaTests`,
  `SqlServerLeastPrivilegeTests`, `SqlServerHostedClientTests`, `SqlServerAssignmentSafetyTests`) 5/5.
- [x] ZooKeeper smoke classes (`SingleClientTests`, `AclTests`, `BarrierOwnershipTests`, `ZooKeeperTelemetryTests`) on the
  final tree, the README's three-node ensemble: **18/18** on 3.8.8 (48 s) and on 3.9.7 (45 s), 2026-11-28.
- [x] Public API against 6.0.0, every public type and member of the eight assemblies listed by metadata from builds of
  `origin/main` and this branch (2026-11-28): added `RebalancerClient.DisposeAsync`, `WaitForAssignmentAsync`,
  `AddOnAssignmentHandler`, `AddOnUnassignmentHandler`, `: IAsyncDisposable`; `HostedRebalancerServiceCollectionExtensions`,
  `IRebalancerHandler`; `RebalancerHealthChecksBuilderExtensions.AddRebalancerHostedClient`; `[Obsolete]` on
  `SqlServerProvider`, `PostgreSqlProvider`, `RedisProvider` `.GetAssignedResources(CancellationToken)`. Nothing
  removed or changed.
- [x] Packages: `dotnet pack` of every `src/` project gives the eight packages at 6.1.0, depending on each other at
  6.1.0; the only new third-party reference is `Microsoft.Extensions.Hosting.Abstractions` 10.0.14 (DI package).
- [x] Dependency scan: "No vulnerable packages." (2026-11-28).
- [x] Mixed group, 6.0.0 and 6.1.0 SQL Server nodes as separate processes, on the final code (2026-11-28, after
  re-check 1 of the independent review; throwaway harness outside the repository, one node built against
  `origin/main`, one against this branch with the PRB-0012 code; resources `r1`–`r4`, lease 5 s, heartbeat 1 s). Four
  scenarios, each on the **6.0 schema** and on the **6.1 schema** (ADR-0043's clustered shape, so 6.0 nodes on it too);
  no resource held by two nodes at any time in any of the eight runs (checked from the logs):
    - **together:** 6.1 coordinated, 6.1 `r1,r2`, 6.0 `r3,r4`; both stopped reporting `Stopped`.
    - **6.0 joins a running 6.1 node:** rebalances of 0.4–0.5 s (6.1 coordinating); two each, then all four to 6.1 when
      6.0 stopped.
    - **6.0 killed (`SIGKILL`):** 6.1 took all four 5.1–5.2 s later. **6.1 killed:** 6.0 took all four 9.5–10.5 s
      later (its 5 s barrier included).
  An earlier run of the same scenarios, before the rebase (`77ad375`, 6.0 schema), had the same outcomes.
- [x] Workflows: actionlint 1.7.7 clean; the tag check accepts `v6.0.0` and rejects `v6.1.0` against 6.0.0; the
  ensemble step started the ensemble in 6 s. The `release` / `workflow_call` path can only be checked on GitHub (Validation plan).
- [x] TLC: **N/A**, accepted by dradoaica (in session 2026-11-28; the first proposal was withdrawn after review
  finding 2):
  the specs model `FollowerTick` as one atomic step. The code's tick is a read then a write, and before PRB-0012 the
  barrier could act between them. With PRB-0012 the barrier passes only on a keep-alive written after the stop, which
  starts a tick after the earlier one has ended, so no barrier decision falls inside a tick and the atomic step is a
  faithful abstraction again. The alternative is to split `FollowerTick` in `LeaderGlobalBarrier.tla`, add the
  keep-alive condition to the barrier, and run the safety configs (TLC was last run 2026-10-23).
- [x] Independent review (pre-MR gate, Tier 1), 2026-11-28:
    - **Reviewer:** Claude Opus 5.5 (most capable class), subagent, independent-reviewer persona, briefed with the
      diff, the governing records and the acceptance criteria only.
    - **Given:** `origin/main..agent/v6.1`; ADR-0038 to ADR-0043, PRB-0010 to PRB-0012, TM-0001 revision 4, this
      record, `docs/tlaplus/README.md`, `.agents/protocols/pre-mr-gate.md`.
    - **Re-checks:** 2 (the limit).
    - **Fixed:** first pass, on the branch before the rebase: (1) superseded ADR-0040 shipped (High): the branch was
      rebuilt on `3bde384` with ADR-0043; (2) a follower slower than one tick between reading its grant and recording
      `Active` could start regranted resources (Medium): PRB-0012, `SlowActivationBarrierTests`; (3) the error path
      also waited for the leadership task's lease calls (Medium): it waits for the role task only,
      `ErrorPathStopOrderTests.ARoleFault_StopsTheHandlers_…`; (4) `PublicApiContractTests` not updated (Low): fixed;
      (5) the empty-group exception (Low): recorded as a deviation. Re-check 1: a custom `IClientService` could weaken
      PRB-0012 (Low): the contract states the guarantees and the coordinator warns; stale or unsupported wording
      (Low): corrected, and the mixed-group rehearsal re-run on the final code. Re-check 2: two wording errors (Low,
      the deadlock note's reason and PRB-0012's "no protocol change"): corrected after the last re-check, so not
      re-checked.
    - **Open:** none blocking. Two risks the reviewer accepted as documented, for dradoaica: a custom `IClientService`
      that breaks the stated contract, and the unverified SQL Server deadlock (Known risks).
    - **Not checked by the reviewer:** integration and ZooKeeper suites, Docker and the mixed-group rehearsal (results
      recorded above, not reproduced); TLC; the workflows on GitHub; Redis with replicas or failover; PostgreSQL at
      non-default isolation levels.

## Known risks

- **A custom `IClientService` can weaken PRB-0012** (independent review, re-check 1, finding 1, Low): the barrier
  relies on the keep-alive stamping and reading the record in one operation and on `TimeNow` from the store's clock,
  as the built-in services do. `IClientService` now states both; the coordinator logs a warning when `TimeNow` is
  unset. No built-in backend is affected.
- **A possible deadlock on SQL Server, unverified** (re-check 1, open question): with ADR-0043's nonclustered key, a
  keep-alive (key, then row) and the expiry `DELETE` (row, then key) lock in opposite orders, so they could deadlock
  when a node resumes just as its expired record is deleted. SQL Server ends one of them with error 1205. Neither
  statement is retried (on SQL Server only connection opening and the lease service check for transient errors):
  a failed keep-alive faults the role task, so the error path stops the handlers and the client restarts (or aborts
  without auto-recovery); a failed expiry is caught, logged and tried again on the next tick. Not reproduced.

## Implementation plan

1. Code, tests, docs and version 6.1.0 on `agent/v6.1`.
2. Complete the preconditions; record the results here.
3. Pull request; a human reviews, approves and merges into `main`. The merge publishes nothing (ADR-0041).
4. A human publishes the GitHub release:
   `gh release create v6.1.0 --target <merged commit> --title 6.1.0 --notes-file docs/release-notes/6.1.0.md`;
   `release.yml` checks the tag, runs every suite of `tests.yml` for it, and publishes the eight packages.

## Validation plan

- On the merge: "Tests" succeeds, including the new `zookeeper-smoke` job (optional on pushes, its result recorded).
- On the release: "Release Packages" runs `version`, `tests` (all jobs, ZooKeeper smoke required) and `release`, and
  pushes the eight packages at 6.1.0.

## Rollback plan

Redeploy 6.0.0 (still on the feed; nothing is deleted at this release). The table shape can stay (6.0 runs on it) or
be restored with `db/sqlserver/upgrade/6.1-cluster-clients-by-resource-group-rollback.sql`. If `release.yml` misbehaves, a revert of its commit restores
6.0's publishing.

## Communications

Release notes `docs/release-notes/6.1.0.md`; README (async API, hosted client).

## Approvals

| Role                   | Name      | Date                                                 |
|------------------------|-----------|------------------------------------------------------|
| Maintainer (code)      | dradoaica | 2026-11-28 (approved in session, before the release) |
| Release / CAB (or org) | dradoaica | 2026-11-28 (approved in session, before the release) |

Approved while the final integration run, the SQL Server schema test on the reformatted scripts, the ZooKeeper smoke
run and the final independent review were still to come; the approval covers them passing. A failure or an open
review finding among them is reported to dradoaica before the merge, not released.

## Post-implementation

- **Actual outcome (2026-11-28 UTC):**
  - dradoaica squash-merged `agent/v6.1` into `main` as `d604416` (its tree identical to the branch's final commit
    `637c241`, no CI-skip marker) and pushed it. The push started "Tests" only; no "Release Packages" run (ADR-0041).
  - "Tests" on `d604416` succeeded, 14:12:21–14:33:14 UTC
    (https://github.com/dradoaica/Rebalancer/actions/runs/46153445092): unit tests 147/147, "No vulnerable packages.",
    integration tests without ZooKeeper 119/119 in 19.3 min; the first `zookeeper-smoke` run on GitHub 18/18 in
    49.9 s (job 1 min 44 s; optional on pushes).
  - dradoaica published the GitHub release `v6.1.0` on `d604416ab7d6973b991a519c15a650157000e7b4`, 14:37:22 UTC
    (https://github.com/dradoaica/Rebalancer/releases/tag/v6.1.0). "Release Packages" ran on the `release` event,
    14:37:25–14:58:22 UTC (https://github.com/dradoaica/Rebalancer/actions/runs/46155614519): `version` (tag matches
    6.1.0), `tests / tests` (unit 147/147, scan clean, integration 119/119 in 18.2 min), `tests / zookeeper-smoke`
    (18/18 in 51.1 s, required), then `release` pushed all eight packages at 6.1.0: `Rebalancer.Core`,
    `Rebalancer.LeaseCoordination`, `Rebalancer.SqlServer`, `Rebalancer.PostgreSql`, `Rebalancer.Redis`,
    `Rebalancer.ZooKeeper`, `Rebalancer.Extensions.DependencyInjection`, `Rebalancer.Extensions.Diagnostics.HealthChecks`.
    The feed lists 6.1.0 and 6.0.0 for each; nothing was deleted (Rollback plan).
  - Both validation checks are met.
- **Known risks accepted:** dradoaica accepted both risks of "Known risks" in session on 2026-11-28: a custom
  `IClientService` that breaks the stated contract can weaken PRB-0012; the unverified SQL Server deadlock between a
  keep-alive and the expiry `DELETE`.
- **Deviations:**
  - The first `gh release create` used the short SHA `d604416` as `--target`; GitHub rejected it (HTTP 422, "tag_name
    is not a valid tag", "target_commitish is invalid") and created nothing. Repeated with the full SHA. CONTRIBUTING.md,
    the change-record template and `release.yml` now say a full SHA or a branch name is needed.
- **Follow-ups:**
  - Make `zookeeper-smoke` required (remove `continue-on-error`) after three green runs in a row; one so far on a push
    (`46153445092`), plus the required run of the release.
  - PRB-0010, PRB-0011, PRB-0012 closure review (dradoaica).
  - Deferred, each needing its own decision record: nullable annotations on the public API; in 7.0, removing the
    `RBR0038` members and `ClientState.NoProvider`, cooperative rebalancing, native Redis hash fields, Unicode
    resource names on SQL Server.

## Sources

- ADRs: `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md`,
  `docs/adrs/0039-hosted-service-registration-of-a-rebalancer-client.md`,
  `docs/adrs/0043-cluster-sql-server-client-records-by-resource-group.md`,
  `docs/adrs/0041-publish-on-a-github-release-after-the-integration-suites.md`, `docs/adrs/0042-zookeeper-client-library.md`
- Problem records: `docs/problem-records/PRB-0010-handlers-start-after-the-error-path-stopped-them.md`,
  `docs/problem-records/PRB-0011-rebalance-waits-at-least-five-seconds.md`,
  `docs/problem-records/PRB-0012-slow-follower-activation-passes-the-stop-barrier.md`
- Threat model: `docs/threat-models/TM-0001-zookeeper-coordination-and-acl.md` (revision 4)
- Previous release: `docs/change-records/CR-0016-release-6-0-0.md`
