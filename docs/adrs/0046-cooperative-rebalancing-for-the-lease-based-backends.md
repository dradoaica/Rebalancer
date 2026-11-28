---
id: ADR-0046
status: Accepted
date: 2026-11-28
decides: "whether a rebalance of the lease-based backends stops only the resources that move (cooperative rebalancing, 7.0)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0021", "ADR-0026", "ADR-0029", "ADR-0038", "PRB-0012" ]
supersedes: [ ]
superseded-by: ""
---

# Cooperative rebalancing for the lease-based backends

## Context and Problem Statement

Every rebalance of a SQL Server, PostgreSQL or Redis group stops everything: the coordinator records `StopActivity` for
every live client, stops its own handlers, waits until every live client is `Waiting` with a keep-alive after the
stop (PRB-0012), and only then grants the new allocation (`Coordinator.RebalanceAsync`). The allocation is computed from
scratch, contiguous slices of the sorted resources, so most resources change owner even when one node joins. Every
host therefore stops and restarts every handler (connections, consumers, warmed caches) on each join, leave or
resource change, and no resource is processed between the stop and the grant: about one tick plus the slowest
handler's stop and start.

Kafka's consumer groups went the same way, from an eager "revoke everything" protocol to an incremental cooperative
one in which only the partitions that move are revoked, over two rebalances (KIP-429; details unverified – please
confirm against the KIP).

ZooKeeper's two modes are out of scope: they keep their own protocols (ADR-0003).

This record decides whether the lease-based backends rebalance cooperatively in 7.0, and in outline how.

## Decision Drivers

* Safety first: no resource is processed by two nodes at once (the TLA+ invariant `NoDoubleAccess`), on every path,
  including the ones PRB-0001, PRB-0003, PRB-0005, PRB-0010 and PRB-0012 fixed.
* A rebalance should disturb only what moves.
* Upgrades: a group must never run two protocols at once without a defined, tested behaviour.

## Considered Options

* **A. Sticky allocation only:** keep the stop-the-world barrier, but compute the new allocation to move as few
  resources as possible. No protocol change: the specs already allow any even split (`docs/tlaplus/README.md`,
  "the allocation is any even split"). Hosts still stop every handler, but resources usually return to the same node,
  which helps hosts whose handlers keep per-resource state.
* **B. Cooperative two-phase rebalance, opt-in per group:** the coordinator computes a sticky target; phase 1 records,
  per client, only the resources it must give up (a revoke list) and waits only for those clients to confirm with a
  keep-alive after the request (PRB-0012's condition, per revoking client); phase 2 grants the freed resources.
  Clients that lose nothing are never stopped. Hosts receive incremental events (resources added / revoked) through
  new handler registrations, next to ADR-0038's full-assignment handlers. The client record gains the revoke list, so
  the stored format changes; a group switches to the protocol through a setting in its group row (or lease hash)
  that operators set after every node runs 7.0, and 7.0 nodes refuse to coordinate a group whose records are in the
  other format.
* **C. Keep the current protocol.**

## Decision Outcome

Proposed: "B, opt-in per group, with A as its allocation", because it is the only option that stops disturbing
resources that do not move, and the opt-in keeps every existing group on today's protocol until its operator decides.

The strongest argument against B: it rewrites the most safety-critical code in the repository, the code in which
PRB-0001, PRB-0003, PRB-0005, PRB-0010 and PRB-0012 were found, for a benefit that only hosts with costly handler
restarts feel, and nobody has reported that cost yet; this record exists because it was proposed in the 6.0 review, not because of a user story. A
alone is a small, protocol-free change that gives part of the benefit. Given that, B is proposed **on condition that**
a user story (or a measurement on a real host) shows the cost of full restarts before implementation starts; without
one, the recommended outcome for 7.0 is A alone. No 6.x minor is planned, so A, too, ships in 7.0 (dradoaica, in
session 2026-11-28).

Outline for B (to be confirmed in review):

* TLA+ first: extend `docs/tlaplus/LeaderGlobalBarrier` (or a new spec) with per-client revoke lists and the two phases,
  split `FollowerTick` into its read and its write (as PRB-0012 showed matters), and check `NoDoubleAccess` and
  liveness before any code.
* Records: the revoke list per client in all three stores (SQL Server and PostgreSQL a column; Redis a field), plus the
  group's protocol setting; schema scripts and an optional upgrade script for each.
* API: new handler registrations for added and revoked resources (ADR-0038's registration style); the full-assignment
  events keep working on both protocols.
* Lease guard (ADR-0026), fencing, record expiry (ADR-0014) and the PRB-0012 barrier condition apply to each phase.

### Consequences

* Good, because a join or leave stops only the resources that move, and the rest keep processing.
* Bad, because the protocol, the stored records, the public API and the specs all change, and each needs its own tests.
* Bad, because a group runs two rebalances per change in cooperative mode (revoke, then grant).
* Neutral: groups that do not opt in keep today's protocol and timing.

### Confirmation

* TLC: the new configs pass safety and liveness, including long pauses and expiry, before implementation.
* Integration: the randomised and network-fault suites in both modes on all three backends; a mixed test showing that
  a 7.0 coordinator refuses a group with 6.x-format records.
* A measurement on the user story's workload: resources unprocessed per rebalance, before and after.

## Sources

- `src/Rebalancer.LeaseCoordination/Roles/Coordinator.cs` (`RebalanceAsync`: stop, barrier, allocation, grant)
- `docs/tlaplus/README.md` (the allocation abstraction; the spec-to-code mapping)
- `docs/adrs/0021-assignment-generation-for-resource-handlers.md`, `docs/adrs/0026-coordinator-acts-only-under-a-valid-lease.md`
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md`
- `docs/adrs/0038-async-lifecycle-and-handlers-of-the-rebalancer-client.md` (handler registrations)
- `docs/problem-records/PRB-0012-slow-follower-activation-passes-the-stop-barrier.md` (the barrier condition)
- KIP-429, Kafka Consumer Incremental Rebalance Protocol (external; details unverified)
