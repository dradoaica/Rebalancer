---
id: PRB-0016
status: Closed
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-12-29)
severity: "High"
depends-on: [ "ADR-0038", "CR-0020" ]
---

# Problem record: a second or failed start breaks the client

## Summary

Calling `RebalancerClient.StartAsync` on a started client was refused by the provider, but the client had already replaced its stop signal. And on SQL Server, PostgreSQL and Redis a start that failed left the provider marked as started.

## Symptoms & impact

- **Symptoms:** after a second `StartAsync`, `StopAsync()` never returns and the handlers keep running. After a failed first start, every retry says "Context already started" and the state stays `PendingAssignment`.
- **Impact:** a node that ends only with its process; or a host that must build a new client after a short store outage, and otherwise never takes part.

## Timeline

| When       | Event                                              |
|------------|----------------------------------------------------|
| 2026-12-29 | Found in an audit of the whole repository at 7.0.1 |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)          |

## Evidence

- `ClientStartTests` on 7.0.1's code: `ASecondStart_…` times out in `StopAsync`, `AStartThatFailed_CanBeRepeated` fails with "Context already started".

## Root cause analysis

`StartAsync` assigned a new `CancellationTokenSource` before asking the provider, and `LeaseCoordinatedProvider` set `started` before registering with the store and did not take it back on an error.

### Contributing factors

- No test started a client twice or with the store down.

## Corrective actions

| Action                                                                                       | Owner     | Status                |
|----------------------------------------------------------------------------------------------|-----------|-----------------------|
| The client refuses a second start before it changes anything; a failed start can be repeated | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                                                      | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** N/A: a code defect found by reading the code.
- **Tests / automation:** `ClientStartTests`.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes; the documentation of `StartAsync`.

## Known errors / workarounds

Before 7.1: call `StartAsync` once per client, and create a new client after a failed start.

## Closure

- **Closed:** 2026-12-29, closure reviewed and approved by dradoaica; fixed in 7.1.0 (CR-0020).
- **Resolution summary:** a second `StartAsync` replaced the client's stop signal before the provider refused it, so `StopAsync` never returned; and a start that failed left the lease-based provider marked as started. Since 7.1.0 a second start is refused before anything changes, and a failed start can be repeated on the same client.
- **Preventive action verification:** `ClientStartTests` ran in "Tests" on `e63b7d7` and again in the release run. Agent governance: N/A as drafted (a code defect).
- **What remains:** after an abort, SQL Server, PostgreSQL and Redis still need a new client; since 7.1.0 the error says so.

## Sources

- `src/Rebalancer.Core/RebalancerClient.cs`, `src/Rebalancer.LeaseCoordination/LeaseCoordinatedProvider.cs`
- `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
