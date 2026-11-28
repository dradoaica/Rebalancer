---
id: PRB-0012
status: Root cause identified
date: 2026-11-28
opened: 2026-11-28
owner: "dradoaica"
approved-by: [ ]            # closure review; set by a human only
severity: "Medium"
depends-on: [ "ADR-0021", "ADR-0029", "PRB-0011" ]
---

# Problem record: a follower slow to record Active passes the stop barrier (SQL Server, PostgreSQL, Redis)

## Summary

A follower reads its grant in the keep-alive, records `Active` with a later, unconditional write, and then starts its
handlers. A coordinator that requests a stop and checks its barrier between that read and that write finds the record
still `Waiting`, takes it as stopped, and grants the resources again. The follower then records `Active` and starts the
resources it read, which another node now has; on its next tick it sees `ResourcesGranted` and `Active` and changes
nothing, so both nodes process them until the next rebalance.

## Symptoms & impact

- **Symptoms:** after two rebalances in quick succession (e.g. a rolling deploy, or a resource change right after a
  node joined), a resource is processed by two nodes until the group rebalances again.
- **Impact:** a safety defect: the overlap is not bounded by one follower interval, the bound ADR-0021 accepts. It
  needs the follower to stall between the keep-alive and the `Active` write for longer than the
  coordinator's first barrier check: 5 s in 6.0 and earlier, one tick (heartbeat / 2.5) with PRB-0011's change, which
  GC pauses, thread-pool starvation or a connection-pool wait can reach. Not observed in the integration suites or
  reported.

## Timeline

| When       | Event                                                                                                |
|------------|------------------------------------------------------------------------------------------------------|
| 2026-11-28 | Independent review of the 6.1 branch, finding 2: reproduced with in-memory fakes                     |
| 2026-11-28 | `SlowActivationBarrierTests` on the 6.1 branch: "follower started r3 while coordinator processes it" |
| 2026-11-28 | dradoaica chose the fix (option 1 of three, in session); fix on `agent/v6.1`, the same test passes   |

## Evidence

- `tests/Rebalancer.UnitTests/SlowActivationBarrierTests.cs`: the real `Coordinator` and `Follower` on one shared
  in-memory client table; the follower's `Active` write takes 700 ms while the coordinator rebalances with a 200 ms
  tick.

## Root cause analysis

The stop barrier (`Coordinator.RebalanceAsync`) took a record's `Waiting` as proof that its node had stopped. That holds
only if the node's last write reflects everything it has read; a tick is not atomic (`Follower.ExecuteFollowerRoleAsync`
reads in `KeepAliveAsync` and writes in `SetClientStatusAsync`), so a `Waiting` read in the middle of a tick is stale.
The fixed 5 s wait before the first check hid this for any stall shorter than 5 s.

### Contributing factors

- `docs/tlaplus/LeaderGlobalBarrier` models `FollowerTick` as one atomic step, so model checking could not find it.
- PRB-0011's fix removed the 5 s wait (not released).

## Corrective actions

| Action                                                                                                                                                                                                                                 | Owner     | Status                     |
|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|----------------------------|
| The barrier counts a client as stopped only when it is `Waiting` **and** its last keep-alive is later than the store's time read right after the stop was recorded: that node began a tick after the stop, so its earlier tick is over | dradoaica | Done (`agent/v6.1`, 6.1.0) |
| Release in 6.1.0 with its change record                                                                                                                                                                                                | dradoaica | Open (CR-0017, Approved)      |

Why it holds on each backend: a node's ticks run one after another, and the keep-alive is the first statement of a
tick, stamped with the store's clock (SQL Server `GETUTCDATE()`, PostgreSQL `clock_timestamp()`, Redis `TIME`), the
same clock as the reference time the coordinator reads (`TimeNow`). A keep-alive stamped after the reference time read
its record after the stop was committed (SQL Server's `UPDATE` reads the committed row; PostgreSQL's `UPDATE` follows the
row to its newest version; Redis's script runs after `TIME`), so it sees `StopActivity`. Rounding of SQL Server
`DATETIME` is monotonic, so a strictly later stamp is later in fact. A custom `IClientService` must give the same two
guarantees (stamp and read in one operation; `TimeNow` from the store's clock): `IClientService` states them, and the
coordinator logs a warning when `TimeNow` is unset (independent review, re-check 1). No stored record, key or message changes, only the condition under which the coordinator accepts a stop; a
rebalance still takes about one tick. A client that never sends a keep-alive leaves the live set after the keep-alive
expiry, as before.

## Preventive measures

- **Agent Governance:** N/A: a code defect; the independent review of the pre-MR gate found it.
- **Tests / automation:** `SlowActivationBarrierTests`; the coordinator unit tests' fakes now model followers that tick (`Ticking`) instead of records that confirm a stop by staying `Waiting`.
- **Monitoring / alerts:** none added.
- **Runbooks / docs:** 6.1.0 release notes.
- **Decision records:** none: the barrier condition is refined within ADR-0029; CR-0017 records whether the TLA+ spec
  is extended to split `FollowerTick`.

## Known errors / workarounds

Until 6.1.0 (6.0 and earlier): keep pauses below 5 s, as the lease guidance already asks.

## Closure

- **Closed:** {set when released}
- **Resolution summary:** {…}
- **Preventive action verification:** {…}

## Sources

- `src/Rebalancer.LeaseCoordination/Roles/Coordinator.cs` (`RebalanceAsync`, the barrier)
- `src/Rebalancer.LeaseCoordination/Roles/Follower.cs` (`ExecuteFollowerRoleAsync`)
- `docs/adrs/0021-assignment-generation-for-resource-handlers.md` (the overlap bound)
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md`
- `docs/problem-records/PRB-0011-rebalance-waits-at-least-five-seconds.md` (the removed 5 s wait)
