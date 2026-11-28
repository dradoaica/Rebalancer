---
id: ADR-0041
status: Accepted
date: 2026-11-28
decides: "which checks run in CI before and besides publishing the packages"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0035", "ADR-0033", "ADR-0042" ]
supersedes: [ "ADR-0035" ]
superseded-by: ""
---

# Publish on a GitHub release, after the integration suites; a ZooKeeper smoke run in CI

## Context and Problem Statement

ADR-0035 gates publishing on the unit tests and the dependency scan, and runs the integration suites without ZooKeeper
in a separate workflow (`tests.yml`). Two gaps remain:

* `release.yml` publishes on every push to `main` and on every tag, without waiting for `tests.yml`. A push whose
  integration suites fail is published if its version is new; a push with an existing version publishes nothing, and
  says so only in the log (`--skip-duplicate`). The integration suites are where this repository's coordination
  defects were found (PRB-0001, PRB-0005, CR-0011), yet they do not gate a release.
* The ZooKeeper backend never runs in CI. Its suites expect the three-node ensemble of the README (containers
  `rbr-it-zk1..3` on ports 2181–2183, `ZkEnsemble.cs`); the randomised ones run 2–8 hours each, so a regression shows
  only in a change record's manual run. Its client library is unmaintained (ADR-0042), which makes a compatibility
  check on every change more valuable.

Most commits here carry `[skip ci]`. GitHub skips workflows triggered by `push` and `pull_request` when the commit
message contains it, and applies skip instructions to those two events only. A tag push is a `push` event, so a
release triggered by tags could be suppressed by the tagged commit's message; GitHub's documentation does not say
either way.

This record decides the checks of CI and of publishing, on the concern ADR-0035 decided, and supersedes it.

## Considered Options

* **A. Keep ADR-0035.**
* **B. Publish on a tag push**, gated on every suite: `release.yml` on `push: tags: [v*]`, calling `tests.yml`
  first. Exposed to the `[skip ci]` question above; a `workflow_dispatch` fallback would cover it.
* **C. Publish on a GitHub release**, gated on every suite:
    * `release.yml` runs on `release: types: [published]` and on `workflow_dispatch` (input: the tag), never on `push`.
      It checks that the release's tag equals `v<Version>` of `src/Directory.Build.props`, calls `tests.yml`
      (`workflow_call`) as a required job, and only then packs and pushes.
    * `tests.yml` keeps running on pull requests and pushes, and gains a job that starts the three ZooKeeper containers
      with the README's commands and runs the short ZooKeeper classes (`SingleClientTests`, `AclTests`,
      `BarrierOwnershipTests`, `ZooKeeperTelemetryTests`), not the randomised, disconnection or network-fault ones.
* **D. C, plus the full ZooKeeper suites on a nightly schedule.**

## Decision Outcome

Chosen option: "C. Publish on a GitHub release", because a release then passes every automated check this
repository has, publishing becomes a deliberate act instead of a side effect of a merge, and the `release` event is
not subject to `[skip ci]` (GitHub applies skip instructions to `push` and `pull_request` only), so the commit
message conventions of this repository cannot suppress a release. A GitHub release also carries the release notes
and the change record's link where users look for them. B would work only after testing how GitHub treats a tagged
`[skip ci]` commit, and would still need the fallback. (Asked in session on 2026-11-28 to pick the most robust
option, the drafting agent chose C.)

The strongest argument against C: it changes the maintainer's release step. Today a merge with a new version
publishes, and the change records are written around that (CR-0013 Post-implementation). With C, nothing publishes
until a human publishes a GitHub release, so a forgotten release delays a fix. And a release created by a workflow
with the default `GITHUB_TOKEN` triggers no other workflow, so releases must be created by a person (or a token of
one). D would also catch randomised failures, but a nightly failure has no pull request to block and needs someone to
read it. Given that a change record already names the commit it releases, publishing a GitHub release for that
commit is the same act, so C is proposed; D can follow in its own record once the smoke job has proved stable.

Release step (for CONTRIBUTING.md and the change-record template):
`gh release create v6.1.0 --target <commit> --title 6.1.0 --notes-file docs/release-notes/6.1.0.md`. The version
check in `release.yml` compares the tag with
`v$(grep -oP '(?<=<Version>)[^<]+' src/Directory.Build.props)` and fails on a mismatch, before any test runs.

**Duration.** Locally (2026-11-28) the four smoke classes, 18 tests, took 45 s on ZooKeeper 3.8.8 and 47 s on 3.9.7,
after the ensemble was up (image pull and start not counted). The hosted runner's time is not known; the job is added
as optional and made required once three runs in a row pass.

### Consequences

* Good, because no package is published without the unit, integration and ZooKeeper smoke suites and the scan passing
  for the released commit, and a release whose tag does not match the version fails instead of publishing nothing
  quietly.
* Good, because `[skip ci]` keeps working as today for documentation commits and cannot block a release.
* Good, because a pull request that breaks the ZooKeeper backend's basics fails in CI.
* Bad, because releasing needs a GitHub release by a person, and the release run takes as long as the test workflow
  (about 19 minutes for the integration suites on the last local run, plus the ZooKeeper job).
* Bad, because the randomised, disconnection and network-fault ZooKeeper suites stay manual (change records keep
  recording them).

### Confirmation

* A release on a commit whose tests fail publishes nothing; a release whose tag differs from `v<Version>` fails the
  job; a push to `main`, with or without `[skip ci]`, publishes nothing.
* The ZooKeeper smoke job passes three runs in a row on pull requests before it is required.
* On acceptance, a human sets ADR-0035 to `Superseded` with `superseded-by: ADR-0041`; CONTRIBUTING.md and the
  change-record template describe the release step.

## Sources

- `docs/adrs/0035-tests-and-dependency-scan-in-ci.md` (Decision Outcome, Consequences)
- `docs/adrs/0033-target-net-10-only.md` (the runner's SDK)
- `docs/adrs/0042-zookeeper-client-library.md` (the smoke job as its compatibility check)
- `.github/workflows/release.yml`, `.github/workflows/tests.yml`
- `README.md` (the ensemble's commands), `tests/Rebalancer.IntegrationTests/ZooKeeper/Helpers/ZkEnsemble.cs`
- GitHub Docs, "Skipping workflow runs" (skip instructions apply to `push` and `pull_request` only; read 2026-11-28)
