---
id: PRB-0018
status: Root cause identified
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ ]            # closure review; set by a human only
severity: "High"
depends-on: [ "ADR-0003", "CR-0020" ]
---

# Problem record: a new follower misses a pending stop and the group stands still

## Summary

ZooKeeper, global-barrier mode. The coordinator counts a new client as soon as its znode exists. If it commands the group to stop before that client watches the status, the client never hears of the command, and the coordinator waits for its confirmation.

## Symptoms & impact

- **Symptoms:** a group does not settle after a node joined; the coordinator logs "waiting for followers to stop".
- **Impact:** every other node has already stopped, so nothing is processed until another client or resource comes or goes. More likely over a slow network.

## Timeline

| When       | Event                                               |
|------------|-----------------------------------------------------|
| 2026-12-29 | Found while a failed test of 7.1.0 was investigated |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)           |

## Evidence

- `GlobalBarrierFollowerTests.ANewFollower_ConfirmsOnlyAStopThatIsAlreadyPending` fails without the fix; the same check failed on 7.0.1's code.
- `NodesComingAndGoingOverASlowLossyNetwork_…` (global barrier) "did not converge" in 2 of 28 runs of 7.0.1 and 2 of 28 runs of the 7.1 branch before the fix. That this defect caused each of them is likely but not proven. With the fixes of PRB-0018 to PRB-0021: 60 of 60 runs passed.

## Root cause analysis

A follower read the status when it set its watch, but did not act on it. At its start it only looked for resources that were already assigned to it.

### Contributing factors

- The test that shows it runs once per CI run at most, and fails rarely.

## Corrective actions

| Action                                                                     | Owner     | Status                |
|----------------------------------------------------------------------------|-----------|-----------------------|
| A follower that finds a stop pending when it sets its watch responds to it | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                                    | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** N/A: a code defect, found by an existing test and by reading the code.
- **Tests / automation:** `GlobalBarrierFollowerTests`.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes.

## Known errors / workarounds

Before 7.1: start or stop any node of the group; the next rebalance reaches every follower.

## Closure

Released in 7.1.0 on 2026-12-29 (CR-0020). Open until dradoaica reviews the closure.

## Sources

- `src/Rebalancer.ZooKeeper/GlobalBarrier/Follower.cs`, `src/Rebalancer.ZooKeeper/GlobalBarrier/Coordinator.cs`
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
