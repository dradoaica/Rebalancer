---
id: PRB-0010
status: Closed
date: 2026-11-28
opened: 2026-11-28
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-11-28)
severity: "Medium"
depends-on: [ "ADR-0021", "ADR-0029", "PRB-0005" ]
---

# Problem record: handlers can start after the error path stopped them (SQL Server, PostgreSQL, Redis)

## Summary

When the leadership task of a lease-based client fails while its role task is starting the handlers, the client loop
stops the handlers first, and the role task starts them afterwards. The handlers then keep running after the error.
Nothing stops them later: the restart writes the record as a new registration (`Waiting`, `StopActivity`, PRB-0005),
and a follower stops its handlers only when its record is `Active`.

## Symptoms & impact

- **Symptoms:** after `OnAborted`, the host sees `OnUnassignment` followed by `OnAssignment`, so its handlers run
  although the client reports `PendingAssignment` (or `Aborted` without auto-recovery). With auto-recovery, the next
  grant raises `OnAssignment` again, with no `OnUnassignment` in between.
- **Impact:** a host that starts consumers in `OnAssignment` and stops them in `OnUnassignment` keeps consuming the
  first assignment's resources while the coordinator gives them to other nodes: two nodes process a resource at once,
  for as long as the process runs. ADR-0021 accepts at most one follower interval of overlap; this one is unbounded.
- **Likelihood:** needs the lease request to fail (after its retries for a transient error) while the role task is
  between reading its grant and invoking the start handlers. That window is one store round trip (`SetClientStatusAsync(Active)`), and the store must fail for the lease but not for that write. It has not been seen
  in the integration suites or reported.

## Timeline

| When       | Event                                                                                              |
|------------|----------------------------------------------------------------------------------------------------|
| 2026-11-28 | Found by reading `LeaseCoordinatedProvider` during the 6.0.0 review                                |
| 2026-11-28 | Reproduced by `ErrorPathStopOrderTests` on 6.0.0: events `stop, start:r1` (expected `start, stop`) |
| 2026-11-28 | Fix on branch `agent/v6.1` (not released); the same test passes; CR-0017 drafted for 6.1.0         |
| 2026-11-28 | Released in 6.1.0 (`d604416`, release `v6.1.0`); closed                                            |

## Evidence

- `tests/Rebalancer.UnitTests/ErrorPathStopOrderTests.cs`: a follower whose `SetClientStatusAsync(Active)` waits
  while its lease request fails. On 6.0.0:
  `Assert.Equal() Failure: Expected ["start:r1", "stop"], Actual ["stop", "start:r1"]`.

## Root cause analysis

`LeaseCoordinatedProvider.StartAsync`, client loop: when the leadership task or the role task ends, the loop cancels
both, and on an error calls `NotifyOfErrorAsync` at once, which runs the stop handlers (`InvokeOnStop`). It waits for
the two tasks only afterwards. A cancelled role task still finishes the step it is in, and neither
`Follower.ExecuteFollowerRoleAsync` nor `Coordinator.StartLocalHandlersAsync` checks the token between recording the
node `Active` and invoking the start handlers. The clean stop path (cancellation) already waited for both tasks first.

### Contributing factors

- The "run the stop handlers, then report the assignment pending" step was copied into seven places (coordinator,
  follower, client loop), each with its own condition, so the error path's order differed from the clean stop's
  without anything showing it.
- No test failed a lease request during a start.

## Corrective actions

| Action                                                                                                          | Owner     | Status                     |
|-----------------------------------------------------------------------------------------------------------------|-----------|----------------------------|
| The client loop waits for both tasks to end before any handler is stopped (`WhenEndedAsync`)                    | dradoaica | Done (`agent/v6.1`, 6.1.0) |
| One place stops the handlers: `Roles/LocalActivity.cs` (`Stop`, `StopIfAssigned`, `KeepAliveOrReRegisterAsync`) | dradoaica | Done (`agent/v6.1`, 6.1.0) |
| Release in 6.1.0 with its change record                                                                         | dradoaica | Done (6.1.0, CR-0017)      |

## Preventive measures

- **Agent Governance:** N/A: the defect is in the code, not in how agents work; the review that found it ran under the
  existing rules.
- **Tests / automation:** `ErrorPathStopOrderTests` (unit, no services) runs in CI with the unit tests.
- **Monitoring / alerts:** none added; `OnAborted` and the health check already report the error.
- **Runbooks / docs:** 6.1.0 release notes.
- **Decision records:** none: the fix keeps the protocol; `docs/tlaplus/LeaderGlobalBarrier` models `StoreError` as one
  step, which the fix makes true of the code.

## Known errors / workarounds

Until 6.1.0: stop and restart the process after `OnAborted` instead of relying on auto-recovery, or have the
`OnAssignment` handler stop any consumers it already runs before it starts new ones.

## Closure

- **Closed:** 2026-11-28, closure reviewed and approved by dradoaica; fixed in 6.1.0 (CR-0017).
- **Resolution summary:** the error path stopped the handlers without waiting for the role task, which could still be
  starting them, so they kept running after the error. The error path now waits for the role task before it stops the
  handlers; the independent review of the fix found it also waited for the leadership task, whose lease calls take no
  token and could delay the stop while no keep-alive was sent, and it now waits for the role task only. One
  `LocalActivity` stops the handlers on every path (seven copies before).
- **Preventive action verification:** `ErrorPathStopOrderTests` (both cases) fail without the fixes and pass with
  them; they ran in "Tests" on `d604416` and in the release run of `v6.1.0` (unit 147/147). Agent governance: N/A, as
  recorded above; the independent review that found the second issue is part of the pre-MR gate already.

## Sources

- `src/Rebalancer.LeaseCoordination/LeaseCoordinatedProvider.cs` (client loop, `InvokeOnStop`)
- `src/Rebalancer.LeaseCoordination/Roles/Follower.cs`, `src/Rebalancer.LeaseCoordination/Roles/Coordinator.cs`
  (`StartLocalHandlersAsync`)
- `docs/adrs/0021-assignment-generation-for-resource-handlers.md` (option D: overlap bounded by one follower interval)
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md` (the shared client loop)
- `docs/problem-records/PRB-0005-recovered-follower-never-reassigned.md` (the record reset on restart)
