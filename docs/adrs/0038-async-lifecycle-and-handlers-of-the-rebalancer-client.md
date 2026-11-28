---
id: ADR-0038
status: Accepted
date: 2026-11-28
decides: "how a host waits for, stops and disposes a RebalancerClient asynchronously and runs async handlers (6.1)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0007", "ADR-0013", "ADR-0016", "ADR-0021", "PRB-0010" ]
supersedes: [ ]
superseded-by: ""
---

# Async lifecycle and handlers of the Rebalancer client

## Context and Problem Statement

`RebalancerClient` (`src/Rebalancer.Core/RebalancerClient.cs`) is synchronous where hosts are not:

* `OnAssignment` and `OnUnassignment` are `EventHandler`s, but starting and stopping a consumer (RabbitMQ, SQS, a
  file share) is async work, so hosts block on it inside the handler (`.GetAwaiter().GetResult()`).
* `Dispose` waits up to 5 s with `Task.Run(...).Wait(5000)`; there is no `IAsyncDisposable`, so `await using` is not
  possible.
* Waiting for an assignment means polling `GetAssignedResources()`, or calling the providers' public
  `GetAssignedResources(CancellationToken)` (SQL Server, PostgreSQL, Redis), which blocks a thread with `Thread.Sleep`
  and cannot be reached through the client.
* `StartAsync(group, null)` fails later: on SQL Server, PostgreSQL and Redis with a `NullReferenceException` on the
  background loop, so the client never runs and reports nothing useful.

This record decides the async additions to `RebalancerClient` in 6.1. They must be additive (a minor release), and
they must keep the guarantee the synchronous handlers give today: **a stop handler has returned before the node
records `Waiting`**, so the coordinator never reassigns a resource a handler still processes (ADR-0021; PRB-0010 is
what happens when that order breaks).

## Decision Drivers

* An async stop handler must be awaited before the stop is confirmed; nothing may be fire-and-forget.
* No change to `IRebalancerProvider`, `OnChangeActions` or the coordination code in 6.1: the defects of this repository
  were in that code (PRB-0001, PRB-0005, PRB-0010), and `docs/tlaplus` maps it action by action.
* Source and binary compatibility for 6.0 hosts.

## Considered Options

* **A. Client-side adapters:** the async API lives in `RebalancerClient` only. An async handler registered with the
  client runs inside the synchronous action the provider already invokes, which waits for it to complete. Both
  providers invoke the actions on thread-pool threads of their own (`Task.Run`, no synchronization context): the
  lease-based role tasks, the ZooKeeper rebalancing tasks, and ADR-0028's suspension, which hands the stop to
  `Task.Run` instead of running it in the ZooKeeper watcher. No action runs on the ZooKeeper library's event thread,
  so the wait blocks the same thread that is blocked today, and cannot deadlock on a context.
* **B. Async actions in `OnChangeActions`:** add `Func<IList<string>, CancellationToken, Task>` lists to the public
  `OnChangeActions` and have both providers (`LeaseCoordinatedProvider`, `ZooKeeper.ResourceManager`) await them.
  Truly async, but it changes the coordination loop of every backend.
* **C. Documentation only:** show the blocking pattern in the README and the examples.

## Decision Outcome

Chosen option: "A. Client-side adapters", because it gives hosts an idiomatic async API with exactly today's ordering
guarantee, and changes no coordination code. B is the target for 7.0, in its own record, checked against
`docs/tlaplus` (a handler's completion is part of the `FollowerTick` step).

The strongest argument against A: it is async on the surface only. Each running handler still holds a thread-pool
thread, so a process with many clients gains no scalability, and a handler that never completes still blocks the
node's keep-alives, exactly as a slow synchronous handler does now (the documented rule: keep stop handlers short).
A changes the host's code, not the library's threading. The goal for 6.1 is a correct API without touching the
protocol, so A is proposed.

Additions (names to be confirmed in review):

* **`RebalancerClient : IAsyncDisposable`.** `DisposeAsync` does what `Dispose` does, without blocking a thread: if
  the client was not stopped, it stops it with the same 5 s bound, then disposes the provider (ADR-0016). The two
  stay equivalent, as `IAsyncDisposable`'s guidance asks; a host that needs longer calls `StopAsync(timeout)` first.
* **`Task<AssignedResources> WaitForAssignmentAsync(CancellationToken)`.** Completes when the state is `Assigned`,
  `Aborted` or `Stopped` (ADR-0007's states), checking the non-blocking `GetAssignedResources()` every 100 ms with
  `Task.Delay` (as `BlockAsync` does); throws `OperationCanceledException` on cancellation.
* **Async handlers:** `AddOnAssignmentHandler(Func<OnAssignmentArgs, CancellationToken, Task>)` and
  `AddOnUnassignmentHandler(Func<CancellationToken, Task>)`. They run after the event's handlers, in registration
  order, each awaited before the next. A start and a stop of one node never overlap (the provider runs them in
  sequence on one task), so the tokens are about the client stopping: an assignment handler's token is cancelled when
  `StopAsync` or `Dispose(Async)` begins, so a start that hangs lets the stop proceed (a stop, clean or after an
  error since PRB-0010, waits for a running start before the stop handlers run); an unassignment handler's token is cancelled when `StopAsync(timeout, …)` gives up waiting. An exception
  from an async handler is treated as one from an event handler is today on that backend: on SQL Server, PostgreSQL
  and Redis the role task fails and the client restarts per `AutoRecoveryOnError`; on ZooKeeper it becomes a
  `TerminateClientException` and the client terminates.
* **Argument checks in `StartAsync`:** `ArgumentNullException` for a null or empty group or null options;
  `ArgumentOutOfRangeException` for a negative `RestartDelay`, `OnAssignmentDelay` or `ClientRecordRetention`
  (`Task.Delay` treats −1 ms as infinite, so a negative delay would hang or fail far from its cause).
* **`[Obsolete]`** (warning, removal in 7.0) on the providers' `GetAssignedResources(CancellationToken)`, pointing to
  `WaitForAssignmentAsync`.

Not in this record: removing `ClientState.NoProvider` and the synchronous events (7.0), nullable annotations on the
public API (a separate record).

### Consequences

* Good, because hosts write `await using var client = …` and async handlers without blocking calls, and the stop
  ordering is unchanged.
* Good, because no provider and no coordination code changes; the TLA+ mapping stays valid.
* Bad, because two ways to subscribe (events and async handlers) coexist until 7.0.
* Bad, because the argument checks make `StartAsync` throw where 6.0 started a client that then failed (null options)
  or hung (negative delays): a behaviour change to state in the release notes.

### Confirmation

* Unit tests (SQL Server fakes, as `SqlServerFollowerFakes`): an async stop handler that awaits 500 ms completes
  before the record is written `Waiting`; `DisposeAsync` stops within 5 s and disposes the provider;
  `WaitForAssignmentAsync` returns for `Assigned`, `Aborted` and `Stopped` and honours cancellation; each argument
  check.
* `PublicApiContractTests` updated for the additions, with nothing removed.
* README and 6.1 release notes show the async pattern; the 6.1.0 change record lists the public API change.

## Sources

- `docs/adrs/0007-non-blocking-get-assigned-resources.md` (the states a wait reports)
- `docs/adrs/0013-explicit-providers-only-remove-static-registry.md` (the client's constructor)
- `docs/adrs/0016-rebalancer-client-owns-its-provider.md` (disposal of the provider)
- `docs/adrs/0021-assignment-generation-for-resource-handlers.md` (the handlers' overlap bound)
- `docs/problem-records/PRB-0010-handlers-start-after-the-error-path-stopped-them.md` (the stop ordering)
- `src/Rebalancer.Core/RebalancerClient.cs`, `src/Rebalancer.Core/OnChangeActions.cs`
