---
id: CR-0019
status: Implemented
date: 2026-11-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-29)
risk: "Low"
change-type: "Normal"
requested-by: "dradoaica"
planned-window: "Library release 7.0.1, after approval"
depends-on: [ "ADR-0025", "ADR-0033", "ADR-0041", "CR-0018" ]
---

# Change record: Rebalancer 7.0.1 – dependency updates on the .NET 10 line

## Summary

A patch release of the eight packages: every package reference moves to its latest patch or minor version that stays on the .NET 10 (LTS) line (ADR-0033). No code, API, behavior or data change. Release notes: `docs/release-notes/7.0.1.md`.

## Motivation / drivers

- Requested by dradoaica (in session 2026-11-29): update the references, keeping Microsoft packages, and packages that depend on them, on .NET 10 LTS.
- Microsoft's 10.0.15 servicing release of the `Microsoft.Extensions.*` and `System.*` packages, and patch releases of `Microsoft.Data.SqlClient`, `Npgsql` and `StackExchange.Redis`.

## Scope

**In scope (Tier 3, maintenance: minor and patch updates of existing dependencies, none added, removed or major-upgraded):**

- `src/`: `Microsoft.Extensions.*` and `System.Security.Cryptography.Pkcs` 10.0.14 → 10.0.15; `Microsoft.Data.SqlClient` 7.1.1 → 7.1.2; `Npgsql` 10.0.3 → 10.0.4; `StackExchange.Redis` 3.4.29 → 3.4.35.
- `tests/`, `examples/` (not packaged): the same, plus `Microsoft.NET.Test.Sdk` 18.11.0 → 18.12.0, `Testcontainers.*` 4.16.0 → 4.17.0, `RabbitMQ.Client` 7.2.2 → 7.3.0, `RabbitMQ.Stream.Client` 1.12.2 → 1.13.0.
- `src/Directory.Build.props`: version 7.0.1. Release notes.

**Out of scope:**

- `Npgsql` 11.0.0: on `net10.0` it depends on `Microsoft.Extensions.DependencyInjection.Abstractions` and `Microsoft.Extensions.Logging.Abstractions` 11.0.0 (.NET 11 line).
- The `Microsoft.Extensions.*` / `System.*` 11.0.0 packages (.NET 11 line).
- `Microsoft.Data.SqlClient` 8.0.0: still on the 10.0.15 packages, but a major upgrade of a shipped dependency (Tier 1 by default, `.agents/AGENTS.md`); it needs its own decision record.
- `Newtonsoft.Json`, `ZooKeeperNetEx`, `xunit`, `xunit.runner.visualstudio`, `Xunit.SkippableFact`, `StackExchange.Redis.DataTypes`: already on their latest version.

Checked on nuget.org (2026-11-29): no updated dependency brings a package of the .NET 11 line; the 10.0.x and 8.x/9.x lower bounds that `StackExchange.Redis` 3.4.35, `Npgsql` 10.0.4, `Microsoft.Data.SqlClient` 7.1.2, `Testcontainers` 4.17.0 and the RabbitMQ clients declare all resolve to 10.0.x. `dotnet list package --include-transitive`: no `Microsoft.*` or `System.*` package at 11.x (the 18.12.0 test platform packages follow Visual Studio's versioning).

## Impact assessment

| Area                  | Impact                                                                                                                                                                                              |
|-----------------------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Users / customers     | Hosts resolve the newer dependency versions (NuGet lowest-applicable: at least these). No code change.                                                                                              |
| Services / components | None beyond the updated assemblies. 7.0.0 and 7.0.1 nodes share a group.                                                                                                                            |
| Data / schema         | None.                                                                                                                                                                                               |
| Security              | No change to the threat models. Dependency scan clean before and after. ADR-0025's direct Pkcs reference stays, at 10.0.15 (`Microsoft.Data.SqlClient` 7.1.2 still brings 9.0.21 on .NET 10 hosts). |
| Operations            | None. Any upgrade order. Releasing: `gh release create v7.0.1`.                                                                                                                                     |

## Preconditions

- [x] Decision records: none new (Tier 3). ADR-0033 (target .NET 10), ADR-0025 (Pkcs reference), ADR-0041 (release gating) apply unchanged.
- [x] Build (Release, warnings as errors): 0 warnings, 0 errors (2026-11-29).
- [x] Unit tests: 171/171 (2026-11-29; 7.0.0: 171).
- [x] Dependency scan: `scripts/check-vulnerable-packages.sh Rebalancer.slnx`: "No vulnerable packages." (2026-11-29).
- [x] Packages: `dotnet pack` of SQL Server, PostgreSQL and Redis gives 7.0.1, declaring `Microsoft.Data.SqlClient` 7.1.2 and `System.Security.Cryptography.Pkcs` 10.0.15, `Npgsql` 10.0.4, `StackExchange.Redis` 3.4.35 (2026-11-29).
- [x] Governance check: `python3 -I scripts/govern_check.py --base origin/main`: 0 findings (2026-11-29).
- [ ] Integration tests, all but ZooKeeper, and the ZooKeeper smoke classes: **not run locally** (no Docker daemon in the agent session), accepted by dradoaica (in session 2026-11-29). They run in "Tests" on the push to `main`, and again in "Release Packages" for the tag (ADR-0041), which publishes nothing unless they pass.
- [ ] Rollback procedure validated: not rehearsed, accepted by dradoaica (in session 2026-11-29); rollback is pinning 7.0.0 (no data or protocol change).
- [x] Independent review (pre-MR gate): **N/A** for Tier 3 (required for Tier 1–2 only), accepted by dradoaica (in session 2026-11-29).

Approved by dradoaica on 2026-11-29 (in session), with the two open preconditions above accepted. No pull request: dradoaica squash-merges `agent/v7.0.1` into `main` locally and pushes.

## Implementation plan

1. Version 7.0.1, references and release notes on `agent/v7.0.1`, committed locally.
2. dradoaica squash-merges `agent/v7.0.1` into `main` and pushes; the commit must not carry a CI-skip marker, so "Tests" runs. The push publishes nothing (ADR-0041).
3. After "Tests" succeeds, dradoaica publishes the GitHub release: `gh release create v7.0.1 --target <full 40-character SHA of the merged commit> --title 7.0.1 --notes-file docs/release-notes/7.0.1.md`; `release.yml` checks the tag, runs every suite of `tests.yml` and publishes the eight packages.

## Validation plan

- On the push to `main`: "Tests" succeeds, the integration suites and the ZooKeeper smoke job included.
- On the release: "Release Packages" runs `version`, `tests` and `release`, and pushes the eight packages at 7.0.1.

## Rollback plan

Hosts pin 7.0.0 again; nothing to undo in data or configuration; nothing is unlisted.

## Communications

Release notes `docs/release-notes/7.0.1.md` on the GitHub release.

## Approvals

| Role         | Name      | Date       |
|--------------|-----------|------------|
| Change owner | dradoaica | 2026-11-29 |

## Post-implementation

- **Actual outcome (2026-11-29 UTC):**
    - dradoaica squash-merged `agent/v7.0.1` into `main` as `d20f4f7` (its tree identical to the branch's commit `eb66e61`, no CI-skip marker; no pull request) and pushed it. The push started "Tests" only; no "Release Packages" run (ADR-0041).
    - "Tests" on `d20f4f7` succeeded, 09:51:30–10:11:01 UTC (https://github.com/dradoaica/Rebalancer/actions/runs/46249445337): unit tests 171/171, "No vulnerable packages.", integration tests without ZooKeeper 126/126 in 18.0 min; `zookeeper-smoke` 18/18 in 48.7 s. This covers the integration precondition left open (not run locally, accepted by dradoaica).
    - dradoaica published the GitHub release `v7.0.1` on `d20f4f7861872b1d4aab16ff09b0e7415ce1c336`, 10:11:50 UTC (https://github.com/dradoaica/Rebalancer/releases/tag/v7.0.1), with the full SHA. "Release Packages" ran on the `release` event (https://github.com/dradoaica/Rebalancer/actions/runs/46251114116) and succeeded: `version` 10:11:55–10:12:03 UTC; `tests / tests` 10:12:05–10:34:18 and `tests / zookeeper-smoke` 10:12:05–10:13:28 (test counts not retrievable from the reusable workflow's logs with `gh`); `release` 10:34:20–10:34:52, which packed the eight packages at 7.0.1 and pushed each to GitHub Packages ("Your package was pushed." eight times).
    - Both validation checks are met.
- **Deviations:** none from the plan. No pull request, as the plan's step 2 allowed: "Tests" ran on the push only.
- **Follow-ups:**
    - Status set to Implemented, confirmed by dradoaica (in session 2026-11-29).
    - Rollback to 7.0.0 not rehearsed (accepted); no data or protocol change.
    - `Microsoft.Data.SqlClient` 8.0 and the .NET 11 package line: out of scope; an ADR if wanted.

## Sources

- ADRs: `docs/adrs/0033-target-net-10-only.md`, `docs/adrs/0025-pin-patched-system-security-cryptography-pkcs.md`, `docs/adrs/0041-publish-on-a-github-release-after-the-integration-suites.md` (Accepted, Decision Outcome)
- Previous release: `docs/change-records/CR-0018-release-7-0-0.md`
