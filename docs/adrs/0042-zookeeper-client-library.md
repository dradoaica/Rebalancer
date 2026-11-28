---
id: ADR-0042
status: Accepted
date: 2026-11-28
decides: "which ZooKeeper client library the ZooKeeper backend uses in 6.x, and when to revisit it"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0003", "ADR-0012", "TM-0001" ]
supersedes: [ ]
superseded-by: ""
---

# ZooKeeper client library

## Context and Problem Statement

`Rebalancer.ZooKeeper` depends on `ZooKeeperNetEx` 3.4.12.4, a port of the Apache ZooKeeper 3.4 Java client. It is
the whole transport of the backend (sessions, watches, ACLs), used only in `Zk/ZooKeeperService.cs` behind
`IZooKeeperService` (ADR-0012). No decision record covers this dependency; it predates them.

Checked on 2026-11-28:

* **Upstream is inactive.** `shayhatsor/zookeeper` (Apache-2.0, not archived): last commit 2020-02-07, last release
  `release-3.4.12.4` on 2019-10-04, which is still the latest on NuGet (targets .NET Framework 4.6.1 and .NET
  Standard 2.0). Open and unanswered: a pull request to fix a connection-loss issue (#54, 2023), a report that the
  NuGet assemblies are Debug builds (#53, 2024), and a request for a 3.4.14 / 3.5 client (#37). #53 is right: the
  `netstandard2.0` assembly Rebalancer uses carries `AssemblyConfiguration("Debug")` and a `DebuggableAttribute` with
  `DisableOptimizations` (modes `0x107`), so the JIT compiles it without optimisation.
* **There is no independent alternative on NuGet.** The other ZooKeeper packages wrap this one: `DistributedLock.ZooKeeper`
  1.0.0, `Microsoft.Orleans.OrleansZooKeeperUtils` 3.8.1, `Rabbit.Zookeeper` 1.0.0 and `Silky.Zookeeper` 3.9.2 depend
  on `ZooKeeperNetEx` (3.4.12.4 or a range from 3.4.9.2). `Vostok.ZooKeeper.Client` 0.1.15 (December 2024; its
  repository was updated in March 2026) merges a patched copy of `ZooKeeperNetEx` 3.4.12.4 into its own assembly and
  exposes its own API.
* **Server versions.** The backend is tested against ZooKeeper 3.8 in every change record. On 2026-11-28 the smoke
  classes of ADR-0041 (`SingleClientTests`, `AclTests`, `BarrierOwnershipTests`, `ZooKeeperTelemetryTests`, 18
  tests) passed on a three-node ensemble of 3.8.8 (45 s) and of 3.9.7 (47 s), with the library unchanged. The
  randomised, disconnection and network-fault suites have not been run on 3.9.

This record decides which library the 6.x ZooKeeper backend uses, and the conditions that reopen the question.

## Considered Options

* **A. Keep `ZooKeeperNetEx` 3.4.12.4 for 6.x, with revisit triggers** and a compatibility check in CI (the ZooKeeper
  smoke job of ADR-0041).
* **B. Fork it into this organisation** (Apache-2.0 allows it, keeping the licence and NOTICE), build it in Release
  and take the fixes needed (e.g. #54), published as a separate package or compiled into `Rebalancer.ZooKeeper`.
  Rebalancer then maintains a ZooKeeper client.
* **C. Move to `Vostok.ZooKeeper.Client`:** maintained, with a patched copy of the same client inside, but a different
  API: `ZooKeeperService.cs` would be rewritten, and its tests are the multi-hour suites. It still speaks the 3.4
  protocol.

## Decision Outcome

Chosen option: "A. Keep, with revisit triggers", because the backend works on ZooKeeper 3.8 as tested in every change
record, `IZooKeeperService` confines the library to one class, and B and C move the same 3.4 client code to a new
owner at the cost of the multi-hour suites, for a defect that has not happened in this backend.

The strongest argument against A: the dependency is abandoned, so a defect or a vulnerability in it has no one to
fix it, and when one is found the fork (B) would have to be built under pressure. A accepts that risk knowingly and
makes it checked: the smoke job runs the backend's basic contract on every change, the dependency scan watches for
advisories, and these triggers reopen the decision in a new record:

* a vulnerability reported against `ZooKeeperNetEx` (the dependency scan fails);
* the ZooKeeper smoke job fails on a supported server version, or support for a newer server is requested and the
  smoke job fails on it;
* a defect traced to the library (connection loss, watches, sessions) in a problem record;
* .NET drops support for a .NET Standard 2.0 library on `net10.0` or later (no such plan is known).

The likely answer to a trigger is B, which this record prefers over C: the fork keeps `ZooKeeperService.cs`, the
protocol behaviour and the tests' expectations unchanged.

### Consequences

* Good, because nothing changes for 6.x users, and the risk is written down with what will make the project act.
* Bad, because a library defect stays unfixable until a trigger fires and a fork lands.
* Bad, because the shipped library is a Debug build that the JIT does not optimise (#53, confirmed above). It works;
  for coordination traffic (a few requests per node per tick) the cost is CPU nobody has measured, not correctness. A
  fork (B) would fix it with a Release build.

### Confirmation

* `docs/threat-models/TM-0001-zookeeper-coordination-and-acl.md` lists the library as a dependency risk with these
  triggers.
* The ZooKeeper smoke job (ADR-0041) runs on every pull request. The run against 3.9 asked for before acceptance is
  recorded in Context (3.9.7, 18/18); supporting 3.9 officially still needs the full ZooKeeper suites on it.

## Sources

- `src/Rebalancer.ZooKeeper/Rebalancer.ZooKeeper.csproj` (the package reference)
- `src/Rebalancer.ZooKeeper/Zk/ZooKeeperService.cs` (the only class that uses the library)
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/adrs/0012-zookeeper-provider-entry-point-for-a-custom-service.md` (`IZooKeeperService`)
- `docs/threat-models/TM-0001-zookeeper-coordination-and-acl.md`
- https://github.com/shayhatsor/zookeeper (commits, releases, issues #37, #53, #54; read 2026-11-28)
- https://www.nuget.org/packages/ZooKeeperNetEx and the `.nuspec` dependencies of the packages above (read
  2026-11-28); https://github.com/vostok/zookeeper.client (`Vostok.ZooKeeper.Client.csproj`)
