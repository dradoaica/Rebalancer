---
id: ADR-0044
status: Accepted
date: 2026-11-28
decides: "whether and when the public API of the Rebalancer packages carries nullable reference type annotations (7.0)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0033", "ADR-0034", "ADR-0038" ]
supersedes: [ ]
superseded-by: ""
---

# Nullable annotations on the public API

## Context and Problem Statement

Two of the eight library projects enable nullable reference types: `Rebalancer.Extensions.DependencyInjection` and
`Rebalancer.Extensions.Diagnostics.HealthChecks`. `Rebalancer.Core`, `Rebalancer.LeaseCoordination` and the four
backend packages do not, so their public types are *oblivious*: a host that enables nullable checks gets no warning
when it passes or reads a null where the library does not expect or produce one. The contracts are in prose instead,
for example `OnAbortedArgs.Exception` ("null when the provider has none"),
`ClientOptions.ClientRecordRetention` (`TimeSpan?`, documented), the optional constructor arguments of `SqlServerProvider` (null meaning "use the built-in
service"), and `ZooKeeperProvider`'s `acl` / `authScheme` (null meaning a default, ADR-0011).

This record decides whether the public API is annotated, how, and in which release.

## Decision Drivers

* Hosts that enable nullable checks (the default for new .NET projects) should see the library's null contracts.
* Annotations must say what the code does; where the code accepts or returns null today without saying so, the
  annotation follows the code, and any change of behaviour is a separate, recorded decision.
* No binary break: annotations are metadata only.

## Considered Options

* **A. Annotate every package in 7.0:** `<Nullable>enable</Nullable>` for all of `src/` (in `src/Directory.Build.props`),
  every public signature annotated to match its current behaviour, nullable warnings treated as errors in the library
  build. Released with 7.0's other breaking changes (ADR-0045).
* **B. Annotate package by package in 6.x minors**, starting with `Rebalancer.Core`. Not available as planned: no further
  6.x minor is planned; 6.1 is the last 6.x feature release (dradoaica, in session 2026-11-28).
* **C. Leave the packages oblivious;** keep the prose contracts.

## Decision Outcome

Proposed: "A. Annotate every package in 7.0", as asked for the 7.0 release (dradoaica, in session 2026-11-28), with no
6.x step. One release carries all new nullable warnings for hosts, together with 7.0's removals, so a host fixes
warnings once.

The strongest argument against A: .NET's own guidance treats adding annotations as a non-breaking change (it adds
warnings, not errors), so annotations need not wait for a major, and one change across eight packages is harder to
review than eight small ones. A is proposed nevertheless because no 6.x minor is planned, and because annotating the
backends will expose signatures whose null behaviour is undocumented or inconsistent (for instance an optional service
argument that one backend accepts as null and another does not, unverified – please confirm while annotating); fixing
those is a behaviour change that belongs in a major. The review burden is split instead: one commit per package, each
with its inventory.

Outline (to be confirmed in review):

* Inventory first: list every public member whose parameters or results can be null today, from the code, not the
  docs, and record any inconsistency as a finding of this change (a deviation in its change record).
* `ZooKeeperNetEx` types in public signatures (`ACL`, `List<ACL>`) are oblivious themselves; their positions are
  annotated as the provider treats them.
* `PublicApiContractTests` gains a check that every exported type of the eight assemblies carries a nullable context.

### Consequences

* Good, because hosts see null contracts in the compiler instead of in prose, and the library's own code is checked.
* Bad, because annotated hosts get new warnings on upgrade (source-level only), and the change touches every file.
* Neutral: no binary change; hosts without nullable checks see nothing.

### Confirmation

* The library build with `<WarningsAsErrors>nullable</WarningsAsErrors>` and no `#nullable disable` except where a
  comment names the reason.
* `PublicApiContractTests` checks the nullable context; the public API diff against 6.x shows annotation changes only,
  apart from the decisions this record lists.
* The 7.0 migration guide lists the annotations hosts are most likely to meet (e.g. `OnAbortedArgs.Exception`).

## Sources

- `src/Rebalancer.Extensions.DependencyInjection/Rebalancer.Extensions.DependencyInjection.csproj`,
  `src/Rebalancer.Core/Rebalancer.Core.csproj` (which projects enable nullable)
- `docs/adrs/0033-target-net-10-only.md` (the language version available)
- `docs/adrs/0034-public-api-of-the-lease-based-backends-in-6-0.md` (the precedent for public API changes in a major)
- `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md` (the 6.1 additions this record annotates
  too)
