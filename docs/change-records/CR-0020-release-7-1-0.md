---
id: CR-0020
status: Implemented
date: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]
risk: "Medium"
change-type: "Normal"
requested-by: "dradoaica"
planned-window: "Library release 7.1.0, after approval"
depends-on: [ "ADR-0014", "ADR-0041", "ADR-0049", "ADR-0050", "CR-0019" ]
---

# Change record: Rebalancer 7.1.0 – safety fixes from the 7.0.1 audit

## Summary

A minor release of the eight packages: eight safety fixes (PRB-0014 to PRB-0021), two smaller ones, four deprecations, shared code for the ZooKeeper roles, and minor and patch updates of the dependencies. No stored data, key or format changes. Release notes: `docs/release-notes/7.1.0.md`.

## Motivation / drivers

- The audit of the whole repository at 7.0.1 (2026-12-29). dradoaica asked for all of its findings to be fixed in 7.1.0 (in session 2026-12-29).
- dradoaica asked for the package references to be updated as well (in session 2026-12-29); done by the rule of CR-0019: the latest minor or patch version that stays on the .NET 10 line.

## Scope

**In scope:**

| Change                                                                                                                              | Tier | Authorized by                  |
|-------------------------------------------------------------------------------------------------------------------------------------|------|--------------------------------|
| A lease-based node stops its handlers when it loses its store                                                                       | 1    | ADR-0049 (Accepted)            |
| Four public members deprecated; `CoordinatorBase` and `FollowerBase`; one retry method for ZooKeeper calls                          | 1    | ADR-0050 (Accepted)            |
| A ZooKeeper coordinator stops its handlers before it closes its session                                                             | 3    | PRB-0014, regression test      |
| A second start is refused; a failed start can be repeated                                                                           | 3    | PRB-0016, regression test      |
| A ZooKeeper client removes the znode of a lost create reply                                                                         | 3    | PRB-0017, regression test      |
| Global barrier: a new follower confirms a stop that is already pending                                                              | 3    | PRB-0018, regression test      |
| Global barrier: a follower withdraws its confirmation before its handlers start, and starts only on a current grant                 | 3    | PRB-0019, regression tests     |
| A ZooKeeper follower never waits for a reply inside an event                                                                        | 3    | PRB-0020, regression tests     |
| A new ZooKeeper role ends the suspension of the previous one                                                                        | 3    | PRB-0021, regression tests     |
| ZooKeeper: a clean stop reports `Stopped`, also when a follower's stop handler fails or the client was started again after an abort | 3    | Cloud review, regression tests |
| `ClientRecordRetention` is at least the lease expiry (ADR-0014 assumes it is longer)                                                | 3    | ADR-0014, regression test      |
| After an error a client always resets its record before it takes part again                                                         | 3    | PRB-0015, regression test      |
| The role loop cannot spin when a stop arrives while it reads its queue                                                              | 3    | Audit finding; no test         |
| Minor and patch updates of existing dependencies, none added, removed or major-upgraded (below)                                     | 3    | ADR-0033, as in CR-0019        |
| Actions in `tests.yml` and `release.yml` pinned to a commit, as in `govern-check.yml`                                               | 3    | ADR-0041 unchanged             |

**Dependencies:**

- `src/`: `StackExchange.Redis` 3.4.35 → 3.6.0; `Microsoft.Extensions.*` and `System.Security.Cryptography.Pkcs` 10.0.15 → 10.0.16 (`StackExchange.Redis` 3.6.0 requires 10.0.16).
- `tests/`, `examples/` (not packaged): the same, plus `Microsoft.NET.Test.Sdk` 18.12.0 → 18.13.0, `xunit.runner.visualstudio` 4.0.1 → 4.0.2, `RabbitMQ.Client` 7.3.0 → 7.3.1, `RabbitMQ.Stream.Client` 1.13.0 → 1.14.0.

**Differences from the outline of ADR-0049**, for the reviewer:

- Item 1: contact is confirmed by a keep-alive, or by the coordinator's own grant, and not by every lease renewal. A renewal comes from another task: it could keep confirming contact while the task that stops handlers hangs.
- Item 3: the role task is left behind as a whole, not each call. It cannot run a handler any more, and it ends before the record is reset.
- Item 3 also says that no late write lands on the new registration. That holds for calls still running in the client. A write that the driver has given up on, but that the network delivers later, is not covered.
- Item 4: if the store is lost while a handler runs, the deadline starts when the handler returns. A handler longer than about a third of the expiry can then still overlap with another node, though no longer than in 7.0.1.
- The role looks for work every 100 ms instead of every second, so a keep-alive is not up to 1 s late. This adds no store calls.

**Differences from ADR-0050**, for the reviewer: it calls the shared ZooKeeper parts identical line for line. Three small things differed and now follow the resource-barrier version: the global-barrier coordinator accepted one more result (which the resource-barrier rebalance never returns), the order of recording a rebalance result, and some log texts of the global-barrier follower, where a cancelled rebalance is now logged as information instead of a warning.

**Out of scope:**

- Major upgrades: `Microsoft.Data.SqlClient` 8.0.0, `Npgsql` 11.0.0, `Microsoft.Extensions.*` and `System.*` 11.0.1. Each needs its own decision record; the last two are on the .NET 11 line.
- A coordinator whose reset fails does not give up its lease, so the group has no coordinator until the lease expires. 7.0.1 does the same.
- A stop while `StartAsync` is still registering leaves the client's record behind until it expires. 7.0.1 does the same.
- Closing the window of a paused process (ADR-0021).
- The enums `GlobalBarrier.CoordinatorEvent` and `GlobalBarrier.FollowerEvent` are public and no longer used; ADR-0050 does not name them, so they stay as they are.

## Impact assessment

| Area                  | Impact                                                                                                                                                                                                                                           |
|-----------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Users / customers     | Stop handlers must finish within about a third of the lease expiry. A long store outage stops handlers earlier and raises `OnAborted`. Warning CS0618 for the four deprecated members. Hosts resolve the newer dependency versions.              |
| Services / components | 7.0 and 7.1 nodes share a group, in any upgrade order. A node has the fixes when it runs 7.1 itself; a group is free of a defect only when all of its nodes do (PRB-0018 and PRB-0019: a joining or starting 7.0 node still affects the others). |
| Data / schema         | None.                                                                                                                                                                                                                                            |
| Security              | No change to the threat models: no new credentials, network paths or stored data. Release actions pinned.                                                                                                                                        |
| Operations            | A group with an expiry of a few seconds and a slow store may now report lost contact; raise its expiry.                                                                                                                                          |

**Existing behavior that could be affected, and why it holds:** the order of handler calls after an error (PRB-0010) and the stop barrier (PRB-0012) have their own tests. A ZooKeeper coordinator whose stop handler fails still reports `Stopped`. If the group's epoch changes while a ZooKeeper client takes over, it looks for the leader again instead of reporting an inconsistent state. The paused-node scenarios now require a node to stop its handlers while it has no store, before it resumes; until 7.0.1 they expected that after the resume. So no integration test resumes a node that still runs handlers for resources given to another node, as a frozen process does (ADR-0021); the paused-follower scenario still checks that the coordinator records "stop" for such a node, and `UnresponsiveFollowerTests` that the node obeys it. The after-granting scenario now uses the monitor's overlap list as well (decided by dradoaica on 2026-12-29, note in US-0024). A lease call that fails while the client is already stopping or restarting is now logged instead of raising a second `OnAborted`. One test, `ARoleFault_StopsTheHandlers_WithoutWaitingForALeaseCallInFlight`, got a longer expiry: its store hangs for 8 s, which with a 5 s expiry is now a lost contact.

## Preconditions

All results are from 2026-12-29, on the code of this change with the updated dependencies.

- [x] Decision records: ADR-0049 and ADR-0050, accepted by dradoaica (in session 2026-12-29). ADR-0014, ADR-0033 and ADR-0041 apply unchanged.
- [x] Build (Release, warnings as errors): 0 warnings, 0 errors. ReSharper inspection of the changed files: 0 warnings.
- [x] Unit tests: 202/202 (7.0.1: 171).
- [x] Integration tests, SQL Server, PostgreSQL, Redis and Valkey: 132/132.
- [x] Integration tests, ZooKeeper, both modes, on a three-node ensemble in containers: 49/49.
- [x] ZooKeeper randomised tests, each capped at 2 minutes (`REBALANCER_RANDOMISED_TEST_MAX_MINUTES=2`): 17/17. The full-length runs were not done. These runs and the repeats below came before the last fix, of the state a ZooKeeper client reports after a clean stop; it touches only stopping and starting again.
- [x] The global-barrier test over a slow, lossy network, repeated: 60 of 60 passed. Before the fixes of PRB-0018 to PRB-0021, 2 of 28 runs did not converge, and the same on 7.0.1. One earlier full run also failed after 84 s with its message lost; PRB-0019 is the likely cause, not a proven one.
- [x] Dependency scan: `scripts/check-vulnerable-packages.sh Rebalancer.slnx`: "No vulnerable packages." in 3 of 3 runs. A run before them ended in an internal error of the .NET runtime (0x80131506) and gave no result.
- [x] Packages: `dotnet pack` gives the eight packages at 7.1.0; Redis declares `StackExchange.Redis` 3.6.0, SQL Server declares `System.Security.Cryptography.Pkcs` 10.0.16.
- [x] Governance check: `python3 -I scripts/govern_check.py --base origin/main`: 0 findings.
- [x] Independent review (pre-MR gate), by an agent with a fresh context: the whole change with two re-checks, then the fixes of PRB-0018 and PRB-0019. Its findings are fixed or listed under Out of scope. It ran on Opus, the author's model family, because the model of another family was not available.
- [x] Cloud review of the whole change (commit `dfd2d40`), including the fixes of PRB-0020 and PRB-0021 and the dependency updates: three findings, all also in 7.0.1. Two are fixed. The third is item 4 of ADR-0049 (Differences, above) and stays.
- [ ] Not independently reviewed: the fixes of those two findings.
- [ ] Not reproduced on an ensemble: PRB-0020 (only that the library holds back the event) and PRB-0021 (unit tests only).
- [ ] 7.0 and 7.1 nodes in one group: by reading the code (no stored format changes); no test ran a mixed group.
- [ ] Rollback procedure validated: not rehearsed; rollback is pinning 7.0.1 (no data or protocol change).

Approved by dradoaica on 2026-12-29 (in session), with the open preconditions above accepted.

## Implementation plan

1. Version 7.1.0, code, tests and documents on `agent/v7.1`.
2. dradoaica reviews and merges into `main`; the commit must not carry a CI-skip marker, so "Tests" runs. The push publishes nothing (ADR-0041).
3. After "Tests" succeeds, dradoaica publishes the GitHub release: `gh release create v7.1.0 --target <full 40-character SHA of the merged commit> --title 7.1.0 --notes-file docs/release-notes/7.1.0.md`.

## Validation plan

- On the push to `main`: "Tests" succeeds, with the pinned actions, the integration suites and the ZooKeeper smoke job.
- On the release: "Release Packages" pushes the eight packages at 7.1.0.

## Rollback plan

Hosts pin 7.0.1 again, in any order; nothing to undo in data or configuration.

## Communications

Release notes `docs/release-notes/7.1.0.md` on the GitHub release.

## Approvals

| Role         | Name      | Date       |
|--------------|-----------|------------|
| Change owner | dradoaica | 2026-12-29 |

## Post-implementation

To be filled in after the release.

Filled in on 2026-12-29, after the release:

- **Actual outcome (2026-12-29 UTC):**
    - dradoaica squash-merged `agent/v7.1` into `main` as `e63b7d7` (its tree identical to the branch's commit `d035490`, no CI-skip marker; no pull request) and pushed it. The push started "Tests" and "govern-check"; both succeeded.
    - "Tests" on `e63b7d7`, 16:34:05–16:56:05 UTC (https://github.com/dradoaica/Rebalancer/actions/runs/52564954651): unit tests 202/202, "No vulnerable packages.", integration tests without ZooKeeper 132/132 in 19.8 min; `zookeeper-smoke` 19/19 in 48.7 s.
    - dradoaica published the GitHub release `v7.1.0` on `e63b7d7afb2b7f0b4f3ed9c7d4395fad933d95cf`, 16:57:25 UTC (https://github.com/dradoaica/Rebalancer/releases/tag/v7.1.0). "Release Packages" ran on the `release` event (https://github.com/dradoaica/Rebalancer/actions/runs/52569260361) and succeeded: `version` 16:57:34–16:57:40 UTC; `tests / tests` 16:57:53–17:19:47 and `tests / zookeeper-smoke` 16:57:47–16:59:12; `release` 17:19:54–17:20:36, which packed the eight packages at 7.1.0 and pushed each to GitHub Packages ("Your package was pushed." eight times). GitHub Packages lists 7.1.0 for all eight.
    - Both validation checks are met.
- **Deviations:** none from the plan. No pull request, as for 7.0.1.
- **Follow-ups:**
    - Status set to Implemented, confirmed by dradoaica (in session 2026-12-29).
    - PRB-0014 to PRB-0021 wait for dradoaica's closure review.
    - A slow start handler on SQL Server, PostgreSQL and Redis (item 4 of ADR-0049): a new decision record if wanted.
    - `Microsoft.Data.SqlClient` 8.0, `Npgsql` 11 and the .NET 11 package line: out of scope; an ADR each if wanted.
    - Not rehearsed or tested, as accepted: the rollback to 7.0.1, and a group with 7.0 and 7.1 nodes.
    - PRB-0014 to PRB-0021 closed on 2026-12-29, approved by dradoaica (in session).

## Sources

- ADRs: `docs/adrs/0014-expire-stale-client-records.md`, `docs/adrs/0041-publish-on-a-github-release-after-the-integration-suites.md`, `docs/adrs/0049-lease-based-node-stops-its-handlers-when-it-loses-the-store.md`, `docs/adrs/0050-zookeeper-public-api-in-7-1.md` (Decision Outcome)
- Previous release: `docs/change-records/CR-0019-release-7-0-1.md`
