---
id: PRB-0021
status: Closed
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-12-29)
severity: "High"
depends-on: [ "ADR-0003", "ADR-0028", "CR-0020" ]
---

# Problem record: a ZooKeeper client that changes role while disconnected never starts its handlers

## Summary

ZooKeeper, both modes. A disconnect suspends the handlers until the connection is back (ADR-0028). If the client changed role in between, the old role no longer listened for the reconnect and the new one did not know of the suspension, so it never ended.

## Symptoms & impact

- **Symptoms:** the log says "on start postponed until the connection is back" at every rebalance, although the connection is back.
- **Impact:** the client holds its share of the resources and does not process them, until the next disconnect and reconnect or a new session. Further rebalances do not help. It needs a disconnect within about a second of a role change, for example when the coordinator goes during a network fault.

## Timeline

| When       | Event                                                              |
|------------|--------------------------------------------------------------------|
| 2026-12-29 | Found by the independent review of the PRB-0018 and PRB-0019 fixes |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)                          |

## Evidence

- `GlobalBarrierFollowerTests.AClientThatChangesRoleWhileDisconnected_StartsItsHandlers` fails without the fix, for both roles.
- 7.0.1 has the same code. It was not reproduced on an ensemble, and whether it caused any of the "did not converge" failures in PRB-0018 is not known.

## Root cause analysis

The suspension belongs to `ResourceManager`, which outlives the role, but only the role that was told of the disconnect could end it.

### Contributing factors

- No test changed the role of a disconnected client.

## Corrective actions

| Action                                                                                                                                                                                                     | Owner     | Status                |
|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|-----------------------|
| A new role ends the suspension before it sets its first watch. The previous role has stopped its handlers by then, and the first watch needs a connection, so the new role hears of every later disconnect | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                                                                                                                                                                    | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** N/A: a code defect, found by the review that the pre-MR gate asks for.
- **Tests / automation:** `GlobalBarrierFollowerTests`; the code is shared by both modes.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes; the safety table of the architecture overview.

## Known errors / workarounds

Before 7.1: restart the client that logs the postponed start.

## Closure

- **Closed:** 2026-12-29, closure reviewed and approved by dradoaica; fixed in 7.1.0 (CR-0020).
- **Resolution summary:** a ZooKeeper client that changed role while disconnected stayed suspended after the connection was back, and held resources without processing them. Since 7.1.0 a new role ends the suspension of the previous one.
- **Preventive action verification:** `GlobalBarrierFollowerTests.AClientThatChangesRoleWhileDisconnected_StartsItsHandlers`, for both roles, ran in "Tests" on `e63b7d7` and again in the release run; it fails without the fix. Agent governance: N/A as drafted (a code defect).
- **What remains:** shown in unit tests only, not on a real ensemble.

## Sources

- `src/Rebalancer.ZooKeeper/FollowerBase.cs`, `src/Rebalancer.ZooKeeper/CoordinatorBase.cs`, `src/Rebalancer.ZooKeeper/ResourceManagement/ResourceManager.cs`
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/adrs/0028-zookeeper-client-stops-handlers-when-disconnected.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
