---
id: ADR-0049
status: Accepted
date: 2026-12-29
decides: "when a node of a lease-based backend stops its resource handlers after losing contact with the store"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-12-29)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0021", "ADR-0028", "ADR-0029", "PRB-0010", "PRB-0012", "PRB-0015" ]
supersedes: [ ]
superseded-by: ""
---

# A lease-based node stops its handlers when it loses contact with the store

## Context and Problem Statement

On SQL Server, PostgreSQL and Redis a node is live while its last keep-alive is younger than the group's expiry (`LeaseExpirySeconds`). When a node loses the store, the others reassign its resources after that time. The node itself stops its handlers only when one of its own store calls **fails**. A call that hangs keeps the handlers running until the driver gives up: the backends set no command timeout, so that is the driver's default (30 s for SQL Server and Npgsql), and the lease calls are tried up to three times with 2 s and 4 s between them.

Reproduced on 2026-12-29 with an in-memory store (PRB-0015): expiry 3 s, calls that hang for 20 s; two nodes ran the same resource for about 15 s. ADR-0028 decided the same question for ZooKeeper only. This record decides it for the lease-based backends (ADR-0029).

## Decision Drivers

* The handlers must stop before the other nodes may take over, with a margin for the stop handlers to run.
* A write that is still on its way when the node gives up must not land after the node has started again (PRB-0012: a late "Waiting" would let a rebalance pass a node whose handlers run).
* No handler may start after the error path stopped them (PRB-0010).
* Nodes whose handlers are slow, and coordinators waiting for others to stop, must not be stopped by mistake.

## Considered Options

* **A. A contact deadline in the shared client loop:** the node stops its handlers when two thirds of the expiry have passed since its last confirmed contact.
* **B. Driver timeouts:** each backend sets a command timeout below the expiry.
* **C. Document only:** advise an expiry well above the driver's timeouts.

## Decision Outcome

Chosen option: **A**, because it is the only one that bounds the time whatever the call is doing (connecting, waiting for a lock, retrying), and it is one change for the three backends.

The strongest argument against A is availability: a store outage longer than two thirds of the expiry now stops the handlers even if the store comes back just before the expiry, and a client without `AutoRecoveryOnError` gives up (`Aborted`) where it might have survived. With the README's 60 s expiry that is an outage of 40 s. A is chosen anyway: other nodes may take over 20 s later, and the library's first promise is that no resource is processed twice.

### Implementation outline

1. **Confirmed contact:** the start time of the last keep-alive that succeeded, or of the last lease request that was granted (while the lease is held, nobody else can reassign). The start time, not the end: it is never later than the time the store recorded.
2. **Deadline:** while the node has an assignment and no handler is running, the client loop (which already looks every 100 ms) checks it. After two thirds of the expiry it takes the existing error path: `OnAborted`, then the stop handlers, then a restart if `AutoRecoveryOnError` is set.
3. **A hanging store call is left behind, not waited for,** so the role task can end and the handlers can stop. Before the node resets its record and starts again it waits for that call to end, so no late write lands on the new registration.
4. **Slow handlers:** the deadline does not run while a handler runs, and starts afresh when it returns. A handler slower than the expiry is as before 7.1.
5. No new option, no schema or record change; 7.0 and 7.1 nodes can share a group.

### Consequences

* Good, because a node cut off from its store stops its handlers at two thirds of the expiry instead of after the driver's timeouts.
* Good, because custom client services (`IClientService`) are covered too.
* Bad, because stop handlers must finish within about a third of the expiry; the README must say so (as it does for ZooKeeper's session timeout).
* Bad, because long outages now raise `OnAborted` and stop the handlers earlier than before.
* Neutral, because a paused process cannot act at all; that window stays as ADR-0021 accepts it.

### Confirmation

* Unit tests with a store whose calls hang: the handlers stop before the expiry; a late write does not reach the new registration; a slow start handler and a long stop barrier do not trigger the deadline.
* An integration test that cuts one node's connection with `TcpFaultProxy`: no resource is processed by two nodes.

## Pros and Cons of the Options

### A. A contact deadline in the shared client loop

* Good, because it covers every call, every backend and custom services in one place.
* Bad, because the client loop gains a state (last contact) that must be kept right.

### B. Driver timeouts

* Good, because it is small and uses what the drivers offer.
* Bad, because connecting has its own timeout, and three tries add up: the total can still exceed a short expiry.
* Bad, because it is written three times, and custom services are not covered.

### C. Document only

* Good, because no behavior changes.
* Bad, because the overlap stays, on every network partition with a short expiry.

## More Information

* ADR-0030 says the PostgreSQL backend "sets a command timeout below the lease expiry"; TM-0004 (D2, revision 2) records that none is set. The threat model describes the code; this record does not add one.
* Not modelled in TLA+: the lease specification has no store that a node cannot reach.

## Sources

- `docs/adrs/0021-assignment-generation-for-resource-handlers.md` (Decision Outcome: the pause window is accepted)
- `docs/adrs/0028-zookeeper-client-stops-handlers-when-disconnected.md` (Decision Outcome: the ZooKeeper counterpart)
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md` (the shared client loop)
- `docs/problem-records/PRB-0010-handlers-start-after-the-error-path-stopped-them.md`
- `docs/problem-records/PRB-0012-slow-follower-activation-passes-the-stop-barrier.md`
- `docs/problem-records/PRB-0015-node-cut-off-from-its-store-keeps-processing.md` (evidence)
