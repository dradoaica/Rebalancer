---
id: PRB-0017
status: Root cause identified
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ ]            # closure review; set by a human only
severity: "Medium"
depends-on: [ "ADR-0003", "CR-0020" ]
---

# Problem record: a lost reply leaves a second ZooKeeper client in the group

## Summary

A client registers with a sequential znode. If the connection drops after ZooKeeper created it but before the reply arrives, the retry created a second one, and the first stayed for as long as the session.

## Symptoms & impact

- **Symptoms:** a client in the group that never answers.
- **Impact:** the coordinator can assign it resources that nobody then processes; in global-barrier mode the group can wait for it; if it has the lowest number, the group has no coordinator. Until the client's session ends.

## Timeline

| When       | Event                                              |
|------------|----------------------------------------------------|
| 2026-12-29 | Found in an audit of the whole repository at 7.0.1 |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)          |

## Evidence

- `BarrierOwnershipTests.AClientWhoseCreateReplyIsLost_LeavesNoSecondZnode` on 7.0.1's code, on a three-node ensemble (2026-12-29): the group holds `c_0000000000` and `c_0000000001`, and only the second is the client's.

## Root cause analysis

Creating a sequential znode cannot simply be repeated: each try makes a new name. `CreateClientAsync` retried after a connection loss as every other call does.

### Contributing factors

- ZooKeeper's documentation describes this case for sequential znodes; the code did not consider it.

## Corrective actions

| Action                                                                                 | Owner     | Status                |
|----------------------------------------------------------------------------------------|-----------|-----------------------|
| After a retried create, the client deletes every other client znode of its own session | dradoaica | Done (`agent/v7.1`)   |
| Release in 7.1.0 with its change record                                                | dradoaica | Done (7.1.0, CR-0020) |

## Preventive measures

- **Agent Governance:** N/A: a code defect found by reading the code.
- **Tests / automation:** `BarrierOwnershipTests.AClientWhoseCreateReplyIsLost_LeavesNoSecondZnode`, part of the ZooKeeper smoke run in CI.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.1.0 release notes.

## Known errors / workarounds

Before 7.1: restart the node that owns the extra znode.

## Closure

Released in 7.1.0 on 2026-12-29 (CR-0020). Open until dradoaica reviews the closure.

## Sources

- `src/Rebalancer.ZooKeeper/Zk/ZooKeeperService.cs`
- `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
