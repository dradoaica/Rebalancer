---
id: PRB-0020
status: Closed
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-12-29)
severity: "High"
depends-on: [ "ADR-0003", "ADR-0028", "CR-0020" ]
---

# Problem record: a ZooKeeper follower waiting for a reply misses the disconnect and keeps processing

## Summary

ZooKeeper, both modes. A follower stops its handlers when the library reports `Disconnected` (ADR-0028). The library delivers events one at a time, and the follower waited for ZooKeeper's reply inside an event. If the connection was lost at that moment, the reply never came and `Disconnected` was not delivered.

## Symptoms & impact

- **Symptoms:** a follower that is cut off just after a change of the group keeps running its handlers.
- **Impact:** once its session has expired, other nodes start the same resources, and both process them until the connection is back. The connection must be lost between the notification and the reply to the request that follows it, about one round trip.

## Timeline

| When       | Event                                                              |
|------------|--------------------------------------------------------------------|
| 2026-12-29 | Found by the independent review of the PRB-0018 and PRB-0019 fixes |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)                          |

## Evidence

- A probe against the three-node ensemble (2026-12-29), with the ZooKeeperNetEx version in use: while one event was held, `Disconnected` had not arrived 30 s after the connection was cut, and came at once when the event was released. Without holding it came at once.
- `GlobalBarrierFollowerTests.AFollowerWaitingForAReply_StillHearsThatItIsDisconnected` fails without the fix, for a change of the status and for the loss of a sibling.
- 7.0.1 has the same code. The double processing itself was not reproduced on an ensemble.

## Root cause analysis

`FollowerBase.process` awaited calls that try again for as long as the connection is lost. The state those calls check comes from the same blocked event queue, so they did not see the loss either. The coordinator does not wait in its events.

### Contributing factors

- That the library waits for each event before the next one was not known; ADR-0028 relies on `Disconnected` arriving in time.
- The partition tests cut a node off only after the group had settled.

## Corrective actions

| Action                                                                            | Owner     | Status                |
|-----------------------------------------------------------------------------------|-----------|-----------------------|
| A follower's event handler only starts the calls to ZooKeeper and returns at once | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                                           | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** N/A: a code defect, found by the review that the pre-MR gate asks for.
- **Tests / automation:** `GlobalBarrierFollowerTests`; the code is shared by both modes.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes; the safety table of the architecture overview.

## Known errors / workarounds

Before 7.1: none that excludes it. A longer session timeout gives a short interruption more time to end before others take over.

## Closure

- **Closed:** 2026-12-29, closure reviewed and approved by dradoaica; fixed in 7.1.0 (CR-0020).
- **Resolution summary:** a ZooKeeper follower waited for a reply inside an event, and the library delivers no other event meanwhile, so it did not hear that it was disconnected and kept its handlers running. Since 7.1.0 the event handler only starts such calls and returns at once.
- **Preventive action verification:** `GlobalBarrierFollowerTests.AFollowerWaitingForAReply_StillHearsThatItIsDisconnected` ran in "Tests" on `e63b7d7` and again in the release run; it fails without the fix. Agent governance: N/A as drafted (a code defect).
- **What remains:** that the library holds back the event was shown on a real ensemble; the double processing itself was not reproduced there.

## Sources

- `src/Rebalancer.ZooKeeper/FollowerBase.cs`
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/adrs/0028-zookeeper-client-stops-handlers-when-disconnected.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
