---
id: ADR-0047
status: Accepted
date: 2026-11-28
decides: "how the Redis backend stores a client record (JSON text in one hash field, or one hash field per attribute, 7.0)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0015", "ADR-0020", "ADR-0036", "ADR-0037", "TM-0003" ]
supersedes: [ ]
superseded-by: ""
---

# Redis client records as native hash fields

## Context and Problem Statement

A Redis group's client records live in one hash, `RBR:Clients:{group}` (ADR-0015, ADR-0020): the field is the client id,
the value the whole record as Newtonsoft JSON (`LastKeepAlive`, `ClientStatus`, `CoordinatorStatus`, `FencingToken`,
`AssignedResources`, …). Since 6.0 every guarded write is a Lua script (ADR-0037). The scripts must change one value
inside that JSON text without re-encoding it, because Lua's `cjson` turns an empty list into `{}`, which Newtonsoft
cannot read: they decode the record to check values, then splice text, and the .NET side writes placeholder
constants (`RBR-KEEP-ALIVE-OF-THE-STORED-RECORD`, `-1037001`, `-1037002`) for the fields another writer
owns (`src/Rebalancer.Redis/Utils/RedisScripts.cs`). It works and is tested (CR-0016), but it depends on two JSON libraries
agreeing on number and date text, on placeholders never occurring in data, and on string search inside JSON.

This record decides how a client record is stored so that a script reads and writes the one attribute it needs.

## Decision Drivers

* Scripts that read and write single attributes, with no JSON encoding or text splicing.
* Keep the per-group key set, so the per-group ACL user (`~RBR:Lease:{g} ~RBR:Resources:{g} ~RBR:Clients:{g}`,
  TM-0003) needs no new key patterns.
* Never run a group with two record formats in which nodes cannot see each other.

## Considered Options

* **A. One hash per client,** `RBR:Client:{group}:{id}`, a field per attribute, plus a set `RBR:ClientIds:{group}` to list
  them. Natural layout, but new keys: every per-group ACL user needs `~RBR:Client:{g}:*` and `~RBR:ClientIds:{g}`,
  and listing the group is one read per client (or a script).
* **B. The same hash, one field per attribute:** `RBR:Clients:{group}` keeps its name; its fields become
  `{id}:keepalive`, `{id}:status`, `{id}:coordinator`, `{id}:token` and `{id}:resources` (the resource list as a JSON
  array written by .NET and read by .NET only; scripts move it as an opaque value). Listing stays one `HGETALL`.
* **C. Keep JSON records** (ADR-0037 as is).
* **D. RedisJSON** (`JSON.SET` on paths): needs a module that not every Redis or Valkey deployment has (unverified –
  please confirm for Valkey 8.1).

## Decision Outcome

Proposed: "B. One field per attribute in the same hash", because the scripts then use `HGET` / `HSET` on single fields
and never touch JSON, the keys and therefore the ACL users stay exactly as they are, and listing a group stays one
command.

The strongest argument against B: C works, is tested on both servers, and was the outcome of a careful
decision (ADR-0037) only two releases ago; B changes the stored format, so a group cannot mix 6.x and 7.0 nodes, for a gain
in maintainability that users do not see. A 6.x node reads only JSON fields and a 7.0 node only attribute fields, so
in a mixed group each would ignore the other's records, and a 7.0 coordinator would grant resources to its nodes
while 6.x nodes keep theirs: a double-processing failure, not just an incompatibility. B is therefore proposed only
with these guards:

* 7.0 nodes never coordinate a group in which a JSON-format record is live: a 7.0 coordinator that finds one stops and
  reports why (the client aborts with a clear message, or retries per `AutoRecoveryOnError`).
* The 7.0 migration guide requires Redis groups to upgrade all nodes at once, as 2.1 and 4.0 did; records are
  re-created at start, so no data migration is needed (a 7.0 node deletes JSON records older than the retention).

### Consequences

* Good, because the scripts lose the text splicing, the placeholders and `cjson`, and each write touches one or two
  fields.
* Good, because keys and ACL users do not change.
* Bad, because a Redis group must upgrade all nodes at once, and the guard above must be tested.
* Neutral: SQL Server and PostgreSQL are not affected.

### Confirmation

* The Redis suites on Redis 7.0 and Valkey 8.1.11, including the per-group ACL user tests unchanged.
* `RedisNetworkFaultTests` with the PRB-0009 seed alone, as for ADR-0037.
* A test in which a 6.x JSON record is live: the 7.0 coordinator refuses the group and grants nothing.
* TM-0003 reviewed (no new key, no new command expected).

## Sources

- `src/Rebalancer.Redis/Utils/RedisScripts.cs` (the scripts and placeholders), `src/Rebalancer.Redis/Clients/ClientService.cs`
- `docs/adrs/0015-store-redis-clients-per-resource-group.md`, `docs/adrs/0020-per-group-redis-leases-and-resources.md`
- `docs/adrs/0036-redis-coordinator-writes-client-records-one-at-a-time.md`
- `docs/adrs/0037-redis-guarded-writes-as-server-side-scripts.md` (the current design and why)
- `docs/threat-models/TM-0003-redis-coordination.md` (the per-group ACL user)
- `docs/release-notes/migrating-to-6.0.md` (the ACL user's key patterns)
