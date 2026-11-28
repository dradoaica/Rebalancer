---
id: PRB-0003
status: Closed
date: 2026-10-18
opened: 2026-10-18
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only
severity: "High (assignment safety, short window)"
depends-on: [ "ADR-0002", "ADR-0014", "ADR-0019", "US-0005", "US-0006", "US-0013", "CR-0004" ]
---

# Problem record: A resumed SQL Server / Redis follower keeps processing resources that were reassigned

## Summary

A follower that pauses for longer than the keep-alive expiry, but shorter than the client-record retention, is
declared dead and its resources are reassigned. When it resumes, it keeps processing its old resources until the
coordinator's next rebalance stops it. Two nodes can process the same resource during that window.

## Symptoms & impact

- **Symptoms:** after a long GC pause, VM freeze, or network stall on one node, two nodes report the same resource as
  assigned for up to about one coordinator heartbeat interval after the paused node resumes.
- **Impact:** duplicate processing of a resource for a few seconds, which breaks the core guarantee of ADR-0002 /
  US-0013 in that window. It exists in 2.x and is unchanged by 3.0.

## Timeline

| When       | Event                                                                               |
|------------|-------------------------------------------------------------------------------------|
| 2026-10-18 | Found by code review while designing ADR-0014's re-registration safety (3.0.0 work) |
| 2026-10-18 | Reproduced by a unit test; fix proposed in ADR-0019                                 |
| 2026-10-18 | ADR-0019 accepted; fix and regression tests implemented for 3.1.0 (CR-0004)         |
| 2026-10-18 | 3.1.0 released (CR-0004 Implemented); closure prepared for human review             |

## Evidence

- `src/Rebalancer.SqlServer/Roles/Coordinator.cs` (identical in `src/Rebalancer.Redis/Roles/`):
  `TriggerRebalancingAsync` sends `StopActivityAsync` only to the **live** clients from `GetLiveClientsAsync`, so the
  paused node's record keeps `CoordinatorStatus = ResourcesGranted`, `ClientStatus = Active`.
- `Roles/Follower.cs`: with `ResourcesGranted` and `Active` the follower only logs its state, so a resumed node
  continues with its old assignment.
- The next coordinator heartbeat sees the node live again, the client set changes, and it rebalances. That bounds the
  window.
- Reproduced on 2026-10-18 by a unit test with an in-memory client table (SQL Server roles): the follower was granted
  `r1` and its keep-alive was 5 minutes old (expiry 1 minute). The coordinator reassigned `r1` to itself. The resumed
  follower then ran its role and invoked its stop actions 0 times (expected 1). The test was a throwaway; the
  regression test comes with the fix (ADR-0019).

## Root cause analysis

A follower decides whether it may keep processing only from its own record. Nothing tells it that the coordinator
considered it dead in the meantime. The record does not carry the fencing token or epoch of the assignment it
holds, compared with the coordinator's current one. The demoted-coordinator fix (PRB-0001) and ADR-0014's
re-registration both cover related cases, but not this one: the record has not expired yet.

### Contributing factors

- Liveness is judged by the coordinator; the follower has no lease of its own.
- The integration tests do not pause a node past the keep-alive expiry.

## Corrective actions

| Action                                                                                                           | Owner | Status                                                                                              |
|------------------------------------------------------------------------------------------------------------------|-------|-----------------------------------------------------------------------------------------------------|
| Decide the fix in a decision record                                                                              |       | Done: ADR-0019 (Accepted), option A                                                                 |
| Coordinator records stop for non-live clients that still hold an assignment (both backends)                      |       | Done (released in 3.1.0, CR-0004)                                                                   |
| Regression tests: `tests/Rebalancer.UnitTests/UnresponsiveFollowerTests.cs` (fail without the fix, pass with it) |       | Done (released in 3.1.0)                                                                            |
| Integration test that pauses a real follower past the keep-alive expiry                                          |       | Done, not released: `*PausedNodeTests` (2026-10-19; pauses the node's store calls, not the process) |
| Optional full fix: fencing token for resource handlers (ADR-0019 option C)                                       |       | Decided: ADR-0021 (Accepted, option D: no token)                                                    |

## Preventive measures

- **Agent Governance:** N/A; code defect.
- **Tests / automation:** the pause test above.
- **Monitoring / alerts:** N/A (library).
- **Runbooks / docs:** until fixed, set `LeaseExpirySeconds` well above the worst expected pause, as for
  PRB-0001.
- **Decision records:** required for the fix (Tier 1: changes the coordination protocol).

## Known errors / workarounds

Keep the keep-alive expiry well above the longest expected pause of a node.

## Closure

- **Closed:** 2026-10-18 (follow-ups owned by dradoaica)
- **Resolution summary:** fixed in 3.1.0 (CR-0004, ADR-0019). During a rebalance the coordinator records
  `StopActivity` for unresponsive clients that still hold an assignment, so a resumed follower stops at its first tick.
  The window is shortened, not closed: a resumed process can still run its handlers until that tick (ADR-0019,
  release notes 3.1.0).
- **Preventive action verification:**
    - **Done:** regression tests `UnresponsiveFollowerTests` (both backends, mutation-checked) run in the unit suite.
    - **Open, to be owned at closure:** (1) an integration test that pauses a real follower past the keep-alive expiry; (2) ADR-0019 option C, a fencing token for resource handlers, the only full fix (needs its own decision record).
      Closing this record requires an owner for both; until then they stay in the corrective-actions table.
    - **Governance change:** N/A. This is a protocol defect, found by design review; no rule, skill or persona gap.
- **Status of the open follow-ups (appended 2026-10-19):** both are resolved; this record stays closed. (1) The pause
  integration test exists: `SqlServerPausedNodeTests` / `RedisPausedNodeTests` (released in 3.2.0, CR-0005), plus the
  randomised runs (US-0019, 4.1.0). (2) Option C was decided in ADR-0021: option D, no fencing token for now; revisit
  on consumer demand. The corrective-actions table above shows the same.

## Sources

- `docs/adrs/0002-coordinator-follower-lease-and-store-for-sqlserver-and-redis.md`
- `docs/adrs/0014-expire-stale-client-records.md`
- `docs/adrs/0019-stop-unresponsive-followers-holding-reassigned-resources.md`
- `docs/change-records/CR-0004-release-3-1-0.md`
- `docs/user-stories/US-0005-coordinate-via-sql-server-backend.md`, `US-0006-coordinate-via-redis-backend.md`,
  `US-0013-cross-backend-assignment-safety-tests.md`
