---
id: PRB-0015
status: Closed
date: 2026-12-29
opened: 2026-12-29
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-12-29)
severity: "High"
depends-on: [ "ADR-0021", "ADR-0029", "CR-0020" ]
---

# Problem record: a node cut off from its store keeps processing

## Summary

On SQL Server, PostgreSQL and Redis, a node whose store calls hang kept its handlers running until the driver gave up, while the other nodes took over its resources after the lease expiry.

## Symptoms & impact

- **Symptoms:** after a network split between one node and the store, its resources are processed by that node and by another one.
- **Impact:** double processing from the expiry until the driver's timeouts end: up to 113 s measured with a 5 s expiry. It matters most with a short expiry.

## Timeline

| When       | Event                                              |
|------------|----------------------------------------------------|
| 2026-12-29 | Found in an audit of the whole repository at 7.0.1 |
| 2026-12-29 | Fix on branch `agent/v7.1` (not released)          |

## Evidence

- `StoreContactTests` on 7.0.1's code: two nodes hold the same resource while one node's calls hang.
- `ANodeCutOffFromTheStore_…` on 7.0.1's code (2026-12-29), a 5 s expiry and one node's link cut by `TcpFaultProxy`. Time until the node that was cut off stopped processing:

| Store      | A follower cut off | The coordinator cut off |
|------------|--------------------|-------------------------|
| PostgreSQL | 113.3 s            | 60.3 s                  |
| SQL Server | 35.8 s             | 35.2 s                  |
| Redis      | 21.8 s             | 6.0 s                   |

## Root cause analysis

The handlers were stopped only when a store call failed. A hanging call does not fail, no timer ran beside it, and the backends set no command timeout.

### Contributing factors

- ADR-0028 closed the same gap for ZooKeeper only.
- The network-fault tests of these backends used slow links, never a cut one.

## Corrective actions

| Action                                                                                                                                                                                                                        | Owner     | Status                                   |
|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|------------------------------------------|
| Decide when such a node stops (ADR-0049)                                                                                                                                                                                      | dradoaica | Done (accepted by dradoaica, 2026-12-29) |
| `StoreContact`: the client loop stops the handlers two thirds of the expiry after the last contact                                                                                                                            | dradoaica | Done (`agent/v7.1`)                      |
| After an error the client always resets its record, and repeats a failed reset, before it takes part again; without that, a follower kept its old record and was never assigned (found in the review of 7.1.0; also in 7.0.1) | dradoaica | Done (`agent/v7.1`)                      |
| Release in 7.1.0 with its change record                                                                                                                                                                                       | dradoaica | Done (7.1.0, CR-0020)                    |

## Preventive measures

- **Agent Governance:** the problem record template asks whether the other backends have the same defect (PRB-0019).
- **Tests / automation:** `StoreContactTests`; `ANodeCutOffFromTheStore_…` in the three `*NetworkFaultTests` with a real store.
- **Monitoring / alerts:** `OnAborted` now reports the lost contact.
- **Runbooks / docs:** README: stop handlers must finish within about a third of the expiry.
- **Decision records:** ADR-0049.

## Known errors / workarounds

Before 7.1: an expiry longer than the driver's timeouts. A process that is paused altogether keeps the window that ADR-0021 accepts.

## Closure

- **Closed:** 2026-12-29, closure reviewed and approved by dradoaica; fixed in 7.1.0 (CR-0020).
- **Resolution summary:** when the store calls of a SQL Server, PostgreSQL or Redis node hung, the node stopped its handlers only when the driver gave up, long after other nodes had taken over. Since 7.1.0 the client loop stops them itself two thirds of the expiry after the last contact (ADR-0049), and resets the client's record before it takes part again.
- **Preventive action verification:** `StoreContactTests`, and `ANodeCutOffFromTheStore_StopsBeforeTheOthersTakeOver_AndRejoinsWhenHealed` against SQL Server, PostgreSQL and Redis, ran in "Tests" on `e63b7d7` and again in the release run. The integration test failed on 7.0.1's code. The README has the limit for stop handlers.
- **What remains:** if the store is lost while a handler runs, the deadline starts when the handler returns (ADR-0049, item 4), so a handler longer than about a third of the expiry can still overlap with another node, though no longer than in 7.0.1. A paused process keeps the window that ADR-0021 accepts.

## Sources

- `src/Rebalancer.LeaseCoordination/LeaseCoordinatedProvider.cs`, `src/Rebalancer.LeaseCoordination/Store/StoreContact.cs`
- `docs/adrs/0021-assignment-generation-for-resource-handlers.md`
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md`
- `docs/change-records/CR-0020-release-7-1-0.md`
