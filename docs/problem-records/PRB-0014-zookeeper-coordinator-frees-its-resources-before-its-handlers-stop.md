---
id: PRB-0014
status: Closed
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-12-29)
severity: "High"
depends-on: [ "ADR-0003", "ADR-0038", "CR-0020" ]
---

# Problem record: a ZooKeeper coordinator frees its resources before its handlers stop

## Summary

On `StopAsync` a ZooKeeper client that is the coordinator closed its session first and ran its stop handlers afterwards. Closing the session deletes the client's znode and barriers, so another node may start the same resources while the handlers still run. Followers did it in the right order.

## Symptoms & impact

- **Symptoms:** during a normal shutdown or deployment, a resource starts on another node before the stopping node's `OnUnassignment` handlers finish.
- **Impact:** two nodes process the same resource for up to the duration of the stop handlers. Both rebalancing modes.

## Timeline

| When       | Event                                              |
|------------|----------------------------------------------------|
| 2026-12-29 | Found in an audit of the whole repository at 7.0.1 |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)          |

## Evidence

- `ZooKeeperStopOrderTests` on 7.0.1's code: `session closed` comes before `handler finished`, in both modes.
- Not observed with two nodes on a real ensemble; the order alone breaks the promise of `AddOnUnassignmentHandler` (ADR-0038).

## Root cause analysis

On cancellation both `Coordinator` classes cancelled a running rebalance and called `CloseSessionAsync`; the handlers ran later, in `ZooKeeperProvider.TerminateAsync`. Every other exit of the event loop called `CleanUpAsync`, which stops the handlers.

### Contributing factors

- The TLA+ specification models a stop as one step, so it could not show the gap.
- The two coordinators were copies, and no test looked at the order.

## Corrective actions

| Action                                                           | Owner     | Status                |
|------------------------------------------------------------------|-----------|-----------------------|
| Both coordinators call `CleanUpAsync` before `CloseSessionAsync` | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                          | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** N/A: a code defect found by reading the code.
- **Tests / automation:** `ZooKeeperStopOrderTests` (both modes). The coordinators now share one event loop (ADR-0050).
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes; the comment on `StopProcess` in the TLA+ specification.

## Known errors / workarounds

Before 7.1: keep stop handlers short.

## Closure

- **Closed:** 2026-12-29, closure reviewed and approved by dradoaica; fixed in 7.1.0 (CR-0020).
- **Resolution summary:** a ZooKeeper coordinator closed its session before its stop handlers ran, which freed its resources for other nodes while it still processed them. Since 7.1.0 both modes stop the handlers first and close the session afterwards.
- **Preventive action verification:** `ZooKeeperStopOrderTests.ACoordinator_StopsItsHandlersBeforeItClosesTheSession`, in both modes, ran in "Tests" on `e63b7d7` and again in the release run. Agent governance: N/A as drafted (a code defect).
- **What remains:** none.

## Sources

- `src/Rebalancer.ZooKeeper/CoordinatorBase.cs`, `src/Rebalancer.ZooKeeper/ZooKeeperProvider.cs`
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
