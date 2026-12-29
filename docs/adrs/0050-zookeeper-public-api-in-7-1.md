---
id: ADR-0050
status: Accepted
date: 2026-12-29
decides: "which public members 7.1 deprecates, and how the ZooKeeper roles share their code"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-12-29)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0003", "ADR-0012" ]
supersedes: [ ]
superseded-by: ""
---

# Deprecate four unused public members, and share the ZooKeeper roles' code

## Context and Problem Statement

Two questions about the public API came out of the audit of 2026-12-29:

1. Nothing in the library uses `ProviderException` (Core), nor `GetKeeperState`, `DeleteClientAsync` and `WatchEpochAsync` of `IZooKeeperService`. A custom ZooKeeper service (ADR-0012) must implement the three methods for nothing.
2. The coordinators of the two rebalancing modes (ADR-0003) repeat the same event loop, watcher, clean-up and error handling, and so do the two followers. A fix has to be made twice: PRB-0014's defect is in both coordinators. The role classes are public, and C# does not allow a public class to have an internal base class, so sharing the code adds public types.

## Considered Options

* **A. Deprecate and share:** mark the four members `[Obsolete]` in 7.1 and remove them in 8.0; put the shared code in `CoordinatorBase` and `FollowerBase`, public abstract classes that only this package can derive from.
* **B. Share only,** and keep the unused members.
* **C. Neither.**

## Decision Outcome

Chosen option: **A**, because the unused members cost every custom service something and give nothing, and one copy of the event loop means one place to fix.

The strongest argument against A is risk without a new feature: the loops are concurrent code, and the long ZooKeeper suites run only by hand. The deprecation also gives a warning to hosts that use these members, which fails builds that treat warnings as errors. A is chosen anyway: the shared parts are identical line for line today, so they move without being rewritten.

### Implementation outline

1. `[Obsolete]` on the four members, naming 8.0 as the release that removes them. They keep working.
2. `CoordinatorBase` and `FollowerBase` with `private protected` constructors. The role classes keep their names, constructors and members, so compiled hosts keep working.
3. The connection-loss retry that every `ZooKeeperService` method repeats becomes one private method. No public change.

### Consequences

* Good, because several hundred repeated lines go away, and custom services lose three methods in 8.0.
* Bad, because the package has two more public types, of no use to a host.
* Neutral, because behavior does not change.

### Confirmation

* `PublicApiContractTests` and `DeprecationContractTests` cover the public members.
* The ZooKeeper suites run on a three-node ensemble before the release; the change record lists which.

## Sources

- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md` (rebalancing modes)
- `docs/adrs/0012-zookeeper-provider-entry-point-for-a-custom-service.md` (custom ZooKeeper services)
