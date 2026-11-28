---
id: PRB-0011
status: Closed
date: 2026-11-28
opened: 2026-11-28
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-11-28)
severity: "Low"
depends-on: [ "ADR-0022", "ADR-0029" ]
---

# Problem record: a rebalance waits at least 5 s, whatever the heartbeat (SQL Server, PostgreSQL, Redis)

## Summary

The coordinator of a lease-based group waits a fixed 5 s before each check of its stop barrier. Followers confirm
their stop at their next tick (heartbeat / 2.5, 400 ms for a 1 s heartbeat), so in a group with a short heartbeat
almost all of a rebalance is that wait. A group with no follower at all also waits 5 s.

## Symptoms & impact

- **Symptoms:** every rebalance (a node joins or leaves, resources change, a new coordinator) leaves all resources
  unprocessed for at least 5 s, plus the followers' ticks, even with `HeartbeatSeconds = 1`.
- **Impact:** latency. Hosts that lowered the heartbeat to fail over faster do not get faster rebalances.
- **Correction (2026-11-28, independent review of the fix):** the fixed wait also had a safety effect, so "no safety
  effect" was wrong. A follower reads its grant in the keep-alive and records `Active` later, unconditionally; a
  coordinator that requests a stop and checks the barrier in between sees `Waiting` and regrants, and the follower
  then starts resources given to another node. The 5 s wait made that need a 5 s stall; polling once per tick makes
  a sub-second stall enough. Tracked and fixed as PRB-0012 (the barrier also requires a keep-alive after the stop).

## Timeline

| When       | Event                                                                                            |
|------------|--------------------------------------------------------------------------------------------------|
| 2026-11-28 | Found by reading `Coordinator.RebalanceAsync` during the 6.0.0 review                            |
| 2026-11-28 | `BarrierPollIntervalTests` with the 6.0.0 wait: the rebalance took 5.02 s (expected about 0.2 s) |
| 2026-11-28 | Fix on branch `agent/v6.1` (not released); the same test passes                                  |
| 2026-11-28 | Released in 6.1.0 (`d604416`, release `v6.1.0`); closed                                          |

## Evidence

- `tests/Rebalancer.UnitTests/BarrierPollIntervalTests.cs`: a coordinator and one follower that has already
  confirmed; with the fixed wait: "the rebalance took 00:00:05.0202314, not about one tick".

## Root cause analysis

`Coordinator.RebalanceAsync` waited `TimeSpan.FromSeconds(5)` before each barrier check and requested stop again
every 12 checks (60 s). The interval was never derived from the group's heartbeat, which the coordinator knows from
its lease.

### Contributing factors

- The integration tests check that groups converge within tens of seconds, not how long a rebalance takes.

## Corrective actions

| Action                                                                                                                  | Owner     | Status                     |
|-------------------------------------------------------------------------------------------------------------------------|-----------|----------------------------|
| Check the barrier once per tick interval (heartbeat / 2.5), at most every 5 s; request stop again after 60 s, as before | dradoaica | Done (`agent/v6.1`, 6.1.0) |
| Release in 6.1.0 with its change record                                                                                 | dradoaica | Done (6.1.0, CR-0017)      |

This fix left the barrier condition unchanged (every live record `Waiting`), so a shorter wait only changed when it is
seen; PRB-0012 later added a keep-alive after the stop to that condition.
`docs/tlaplus/LeaderGlobalBarrier` does not model time, so the specs are unaffected. The coordinator reads the client
records more often during a barrier (once per tick instead of once per 5 s), at the rate the followers already write.

## Preventive measures

- **Agent Governance:** N/A: a code defect.
- **Tests / automation:** `BarrierPollIntervalTests` (unit, no services).
- **Monitoring / alerts:** the rebalance duration is already traced (ADR-0022, `rebalancer.rebalance` activity).
- **Runbooks / docs:** 6.1.0 release notes.
- **Decision records:** none.

## Known errors / workarounds

None needed: the wait is bounded at 5 s per check, as before.

## Closure

- **Closed:** 2026-11-28, closure reviewed and approved by dradoaica; fixed in 6.1.0 (CR-0017).
- **Resolution summary:** the coordinator waited a fixed 5 s before each check of its stop barrier. It now checks once
  per tick (heartbeat / 2.5, at most 5 s); with PRB-0012's condition a rebalance whose nodes stop at once takes about
  one tick (0.4–0.5 s with a 1 s heartbeat, mixed-group rehearsal in CR-0017). The fix's first claim of "no safety
  effect" was wrong; the independent review found the race it widened, fixed as PRB-0012 before the release.
- **Preventive action verification:** `BarrierPollIntervalTests` fails with the fixed wait and passes with the fix;
  it ran in "Tests" on `d604416` and in the release run. Agent governance: N/A; the unsupported safety claim was caught
  by the pre-MR gate's independent review, which worked as designed (see PRB-0012).

## Sources

- `src/Rebalancer.LeaseCoordination/Roles/Coordinator.cs` (`RebalanceAsync`, the barrier loop)
- `src/Rebalancer.LeaseCoordination/LeaseCoordinatedProvider.cs` (`GetInterval`: heartbeat / 2.5)
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md` (the shared coordinator)
- `docs/adrs/0022-rebalancing-telemetry-contract.md` (the rebalance activity and its duration)
