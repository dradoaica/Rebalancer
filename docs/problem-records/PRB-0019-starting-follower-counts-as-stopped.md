---
id: PRB-0019
status: Closed
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-12-29)
severity: "High"
depends-on: [ "ADR-0003", "PRB-0012", "CR-0020" ]
---

# Problem record: a starting follower counts as stopped and its resources are processed twice

## Summary

ZooKeeper, global-barrier mode. A follower removed its "stopped" znode only after its start handlers had finished. When a rebalance began in between, the coordinator took the old znode for a new confirmation and gave the follower's resources to other nodes while its handlers ran.

## Symptoms & impact

- **Symptoms:** a resource starts on one node while another node still processes it, when a node joins or leaves shortly after a rebalance.
- **Impact:** double processing from the new grant until the follower has finished its start handlers and stopped. The longer the start handlers take, the more likely it is. No network fault is needed.

## Timeline

| When       | Event                                               |
|------------|-----------------------------------------------------|
| 2026-12-29 | Found while a failed test of 7.1.0 was investigated |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)           |

## Evidence

- On 7.0.1's code and a healthy three-node ensemble (2026-12-29), a third node joined while the second ran a start handler of 6 s: in 2 of 2 runs, two of the second node's resources started on other nodes, about 2 s before it stopped.
- `NodesComingAndGoingOverASlowLossyNetwork_NeverProcessAResourceTwiceAtOnce` (global barrier) failed once in the full run of the 7.1 branch, after 84 s. Its message was lost; the short time fits an overlap and not a timeout, so this defect is the likely cause. With the fixes of PRB-0018 to PRB-0021: 60 of 60 runs passed.

## Root cause analysis

The znode says "stopped" but not for which rebalance, and the follower withdrew it too late. Withdrawing it before the handlers start is not enough either: a new rebalance may have read it just before. So the follower must also check, after withdrawing it, that the status it responds to is still the current one.

### Contributing factors

- There is no default mode, and the examples in `src/Rebalancer.ZooKeeper/README.md` use the global barrier.
- The same mistake as PRB-0012, which was fixed for SQL Server, PostgreSQL and Redis only.
- The TLA+ specification `LeaderGlobalBarrier` models the lease-based backends. ZooKeeper's global barrier was accepted as following the same barrier (`docs/tlaplus/README.md`, 2026-10-25), with "waiting" mapped to the "stopped" znode. That mapping was wrong: the znode was still there while the handlers ran.
- No test joined a node while another ran a slow start handler.

## Corrective actions

| Action                                                                                                           | Owner     | Status                |
|------------------------------------------------------------------------------------------------------------------|-----------|-----------------------|
| A follower withdraws its "stopped" znode, checks that the status is unchanged, and only then starts its handlers | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                                                                          | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** the problem record template asks whether the other backends have the same defect.
- **Tests / automation:** `GlobalBarrierFollowerTests`; `NetworkFaultTests.ANodeJoiningWhileAnotherStarts_NeverProcessesItsResources` on a real ensemble, in both modes; part of the ZooKeeper smoke job.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes; the safety table of the architecture overview; the algorithm in `src/Rebalancer.ZooKeeper/README.md`, which described the wrong order; `docs/tlaplus/README.md`.

## Known errors / workarounds

Before 7.1: use the resource-barrier mode, which has a barrier for each resource (stop every node of the group first, then change the mode on all of them). Otherwise keep start handlers short; that makes the overlap less likely but does not exclude it.

## Closure

- **Closed:** 2026-12-29, closure reviewed and approved by dradoaica; fixed in 7.1.0 (CR-0020).
- **Resolution summary:** in global-barrier mode, a follower's "stopped" znode was still there while its start handlers ran, so the next rebalance took it for a confirmation and two nodes processed one resource. Since 7.1.0 the follower withdraws the znode and checks that its grant is current before its handlers start.
- **Preventive action verification:** `GlobalBarrierFollowerTests` ran in "Tests" on `e63b7d7` and again in the release run. `NetworkFaultTests.ANodeJoiningWhileAnotherStarts_NeverProcessesItsResources` passed locally in both modes on a real ensemble; the same sequence overlapped in 2 of 2 runs of 7.0.1.
- **What remains:** every node of the group must run 7.1; a 7.0 follower keeps the defect. ZooKeeper's own steps are still not modelled in TLA+.
- **Decided by dradoaica at this review:** PRB-0012 was the same mistake in the other backends, and its fix did not look at ZooKeeper; PRB-0015 is the same pattern the other way round (ADR-0028 closed the gap for ZooKeeper only). The problem record template now asks for the other backends, and the ZooKeeper smoke job runs the integration test.

## Sources

- `src/Rebalancer.ZooKeeper/GlobalBarrier/Follower.cs`, `src/Rebalancer.ZooKeeper/GlobalBarrier/Coordinator.cs`
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
- `docs/problem-records/PRB-0012-slow-follower-activation-passes-the-stop-barrier.md`
