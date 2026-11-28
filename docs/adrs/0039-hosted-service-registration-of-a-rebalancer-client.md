---
id: ADR-0039
status: Accepted
date: 2026-11-28
decides: "how a host registers a long-running RebalancerClient with the .NET Generic Host (6.1)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0005", "ADR-0016", "ADR-0023", "ADR-0033", "ADR-0038" ]
supersedes: [ ]
superseded-by: ""
---

# Hosted-service registration of a Rebalancer client

## Context and Problem Statement

`Rebalancer.Extensions.DependencyInjection` registers the provider and `RebalancerClient` as **transient**
(ADR-0005): each resolution is a new client with a new provider. A host that runs a client for its whole life
therefore writes its own `BackgroundService` to resolve one client, start it, keep it, and stop it on shutdown, and
gets details wrong that the library knows:

* the health check (ADR-0023) cannot resolve "the" client and must be handed the instance;
* nothing ties the stop to the host's shutdown timeout, so a host whose stop handlers outlast
  `HostOptions.ShutdownTimeout` is ended while they run;
* a host with two groups on different backends cannot use the single `IRebalancerProvider` registration.

This record decides how a host registers a client whose lifetime is the host's, in 6.1. Neither the repository's
examples nor its README use the Generic Host today (they construct clients directly or use `ServiceCollection`).

## Decision Drivers

* One client per resource group per host, started with the host and stopped, handlers included, before it exits.
* The existing transient registrations stay as they are (6.1 is additive).
* As few packages as possible to release, document and scan.

## Considered Options

* **A. A new package, `Rebalancer.Extensions.Hosting`**, depending on `Microsoft.Extensions.Hosting.Abstractions`
  and on the DI and health-check packages.
* **B. The same API in `Rebalancer.Extensions.DependencyInjection`**, which then depends on
  `Microsoft.Extensions.Hosting.Abstractions` (10.0.x, like its other Microsoft.Extensions references).
* **C. A documented `BackgroundService` sample** in the README and the examples; no new API.

## Decision Outcome

Chosen option: "B. The same API in `Rebalancer.Extensions.DependencyInjection`", decided by dradoaica in session on
2026-11-28 (the first draft of this record proposed A): no new package to version, document and scan, and the hosted
registration sits next to the registrations it builds on.

The strongest argument against B: every user of the DI package, including hosts that do not run the Generic Host (the README's `ServiceCollection` example), now takes `Microsoft.Extensions.Hosting.Abstractions` 10.0.x, and a
dependency added to a package cannot be removed before 7.0. It is not one assembly: for `net10.0` it brings the
Configuration, DependencyInjection, Diagnostics, FileProviders and Logging abstractions, of which the DI package has
DependencyInjection and (through `Rebalancer.Core`) Logging today, so three are new, with what they depend on (`Microsoft.Extensions.Primitives`). The cost is small where it lands:
ASP.NET Core and Worker Service hosts already have all of them, and so does every user of
`Rebalancer.Extensions.Diagnostics.HealthChecks`, because `Microsoft.Extensions.Diagnostics.HealthChecks` depends on
the Hosting abstractions. Only hosts outside the Generic Host and without the health check gain assemblies they do not
use. Given that, B is the decision; A stays the way out if that dependency ever proves a problem.

API (names to be confirmed in review):

```csharp
builder.Services.AddRebalancerHostedClient<OrdersHandler>(
    resourceGroup: "orders",
    provider: sp => new SqlServerProvider(connectionString),   // optional: defaults to the registered IRebalancerProvider
    configure: options => options.OnAssignmentDelay = TimeSpan.FromSeconds(70));
builder.Services.AddHealthChecks().AddRebalancerClient("orders");

public sealed class OrdersHandler : IRebalancerHandler
{
    public Task OnAssignmentAsync(IList<string> resources, CancellationToken token) { … }
    public Task OnUnassignmentAsync(CancellationToken token) { … }
    public void OnAborted(OnAbortedArgs args) { … }
}
```

* `AddRebalancerHostedClient` and `IRebalancerHandler` live in `Rebalancer.Extensions.DependencyInjection`.
* The client is a **keyed singleton** (key: the resource group; keyed services, available since .NET 8, ADR-0033
  targets `net10.0`). Its provider comes from `provider`, or from one resolution of the registered
  `IRebalancerProvider`; the client owns and disposes it (ADR-0016).
* The handler is resolved from the container (scoped dependencies through a scope per call) and wired with ADR-0038's
  async handlers, so the stop handler is awaited before the stop is confirmed.
* The hosted service starts the client in `StartAsync` (it does not wait for an assignment) and, in `StopAsync`,
  calls `client.StopAsync(Timeout.InfiniteTimeSpan, cancellationToken)` with the token the host cancels when its
  shutdown timeout elapses, then disposes the client.
* Options come from `configure` (an `Action<ClientOptions>`), not the options pattern: `IOptionsMonitor` and
  `ValidateOnStart` are in `Microsoft.Extensions.Options`, which the Hosting abstractions do not bring, and binding
  from configuration is one line for a host that wants it. The hosted service's `StartAsync` runs ADR-0038's checks
  through `client.StartAsync`, so invalid options fail the host's start. (`HostOptions` itself is in
  `Microsoft.Extensions.Hosting`, not the abstractions; the shutdown timeout reaches the service only as the
  cancellation of its `StopAsync` token.)
* `AddRebalancerClient(resourceGroup)` on `IHealthChecksBuilder` stays in
  `Rebalancer.Extensions.Diagnostics.HealthChecks` and resolves the keyed client with `GetRequiredKeyedService`. That
  package's dependencies do not change: `Microsoft.Extensions.Diagnostics.HealthChecks` 10.0.14 already brings the
  Hosting and DependencyInjection abstractions.

### Consequences

* Good, because one call per group starts and stops the client with the host, and the health check, the client and
  the shutdown agree on which client they mean.
* Good, because no new package: the release, scan and documentation stay at eight packages.
* Bad, because `Rebalancer.Extensions.DependencyInjection` gains `Microsoft.Extensions.Hosting.Abstractions` (and three
  abstraction packages it brings) for every user, a Tier 1 dependency change that only a major release could undo.
* Bad, because it depends on ADR-0038 and cannot ship before the async handlers are accepted.

### Confirmation

* Unit tests with a `HostBuilder` and SQL Server fakes: the client starts with the host; `StopAsync` awaits the
  unassignment handler before the host stops; two groups get two clients with their own providers; the health check
  reports the keyed client; invalid options fail at start.
* An integration test on SQL Server: a host stopped while assigned hands its resources to a second host.
* `DiRegistrationTests` pass unchanged (the transient registrations are untouched); the dependency scan covers the new
  reference; README and the 6.1.0 change record describe the addition.

## Sources

- `docs/adrs/0005-dependency-injection-for-provider-registration-v2.md` (the transient registrations)
- `docs/adrs/0016-rebalancer-client-owns-its-provider.md` (disposal)
- `docs/adrs/0023-health-check-for-a-rebalancer-client.md` (the check's need for the host's client)
- `docs/adrs/0033-target-net-10-only.md` (keyed services available)
- `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md` (async handlers, option checks)
- `src/Rebalancer.Extensions.DependencyInjection/Rebalancer.Extensions.DependencyInjection.csproj`, `examples/`
- NuGet `.nuspec` dependencies of `Microsoft.Extensions.Hosting.Abstractions`, `Microsoft.Extensions.Options` and
  `Microsoft.Extensions.Diagnostics.HealthChecks` 10.0.14, and the types in their `net10.0` assemblies (read
  2026-11-28)
