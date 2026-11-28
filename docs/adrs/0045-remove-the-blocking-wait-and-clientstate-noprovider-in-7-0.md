---
id: ADR-0045
status: Accepted
date: 2026-11-28
decides: "which unused public members 7.0 removes (the RBR0038 overloads, ClientState.NoProvider) and how"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0007", "ADR-0013", "ADR-0023", "ADR-0034", "ADR-0038" ]
supersedes: [ ]
superseded-by: ""
---

# Remove the blocking wait and ClientState.NoProvider in 7.0

## Context and Problem Statement

Two public members have no use left:

* `GetAssignedResources(CancellationToken)` on `SqlServerProvider`, `PostgreSqlProvider` and `RedisProvider` blocks a
  thread with `Thread.Sleep`; 6.1 deprecated it with warning `RBR0038` in favour of
  `RebalancerClient.WaitForAssignmentAsync` (ADR-0038), "removed in 7.0".
* `ClientState.NoProvider` cannot occur: `RebalancerClient`'s constructor rejects a null provider (since 3.0,
  ADR-0013), so the branch of `GetCurrentState` that returns it is dead. The health check (ADR-0023) still lists it.
  It carries no deprecation warning.

`NoProvider` is the enum's first member, so its value is `0`, and `NotStarted` through `Aborted` are `1`–`5`. Enum values
are compiled into callers as constants: a host built against 6.x that tests `state == ClientState.Assigned` compares
with `3`.

No 6.x minor is planned after 6.1 (dradoaica, in session 2026-11-28), so 7.0 is the next release. This record decides
the removal of both members in it.

## Decision Drivers

* SemVer: removals only in a major (the product baseline).
* No silent binary break: a host compiled against 6.x must not read a different state after upgrading.
* The repository's precedent warns a minor ahead (ADR-0034: deprecated in 5.2, internal in 6.0); where that is not
  possible, the migration guide must make up for it.

## Considered Options

* **A. Remove both in 7.0 and keep the other states' values:** remove the three `RBR0038` overloads and
  `ClientState.NoProvider`, and give the remaining members explicit values (`NotStarted = 1`,
  `PendingAssignment = 2`, `Assigned = 3`, `Stopped = 4`, `Aborted = 5`).
* **B. As A, but renumber the states from `0`.**
* **C. Remove the `RBR0038` overloads; deprecate `NoProvider` in 7.0 and remove it in 8.0.**
* **D. As A, after a 6.1.x patch that marks `NoProvider` `[Obsolete]`.**

## Decision Outcome

Proposed: "A", because both members are dead, 7.0 is the next release, and keeping the remaining values means hosts
compiled against 6.x read the same states from 7.0's assemblies.

The strongest argument against A: `NoProvider` gets no deprecation warning before it goes, unlike every earlier
removal (ADR-0034), so a host learns of it only when 7.0 does not compile; C or D would keep the precedent. A is
proposed nevertheless because the member can never be returned: code that names it is a `case` or a comparison that
never matches, so deleting that line is the whole migration, and the compiler error points at it. C keeps a member
that only exists to be deprecated for another major; D adds a warning in a patch release, which a patch should not do.
The migration guide lists `NoProvider` with the replacements of the `RBR0038` members.

A second argument against A: with explicit values starting at `1`, `0` is no longer a member, so
`default(ClientState)` (an unset field, or `AssignedResources` built without a state) is an undefined value that a `switch` may not handle; B
gives the cleaner enum. B is rejected because renumbering is the silent binary break the drivers forbid: `Assigned`
would become `2`, which a 6.x-compiled host reads as `PendingAssignment`. Every provider sets
`AssignedResources.ClientState` explicitly today, so `0` does not occur from the library; the migration guide says so.

Steps (7.0):

* Remove the three overloads and the internal `LeaseCoordinatedProvider.GetAssignedResources(CancellationToken)` they
  call, with the tests that cover them (`SqlServerProviderApiTests`' waiting cases, `AbortedStateTests`' use).
* Remove `NoProvider`, the dead branch in `GetCurrentState` and the health check's `case`; explicit values for the
  remaining states.
* `PublicApiContractTests` pins the values `1`–`5` and asserts the members are gone.

### Consequences

* Good, because the public API loses a blocking call and a state that can never be reported.
* Good, because state values do not change, so a 6.x-compiled host is not misled.
* Bad, because code that names a removed member does not compile against 7.0; `NoProvider` without a warning first.
* Bad, because `default(ClientState)` is no longer a named value.

### Confirmation

* `PublicApiContractTests`: the members are gone; `ClientState`'s values are `1`–`5`.
* The public API diff against 6.1 shows these removals only, besides ADR-0044's annotations.
* The 7.0 migration guide names each removed member, its replacement (or "delete the line"), and the unnamed `0`.

## Sources

- `src/Rebalancer.Core/ClientState.cs`, `src/Rebalancer.Core/RebalancerClient.cs` (`GetCurrentState`)
- `src/Rebalancer.Extensions.Diagnostics.HealthChecks/RebalancerClientHealthCheck.cs`
- `docs/adrs/0007-non-blocking-get-assigned-resources.md`, `docs/adrs/0013-explicit-providers-only-remove-static-registry.md`
- `docs/adrs/0023-health-check-for-a-rebalancer-client.md`
- `docs/adrs/0034-public-api-of-the-lease-based-backends-in-6-0.md` (the deprecate-first precedent)
- `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md` (RBR0038)
