---
id: ADR-0043
status: Accepted
date: 2026-11-28
decides: "how SQL Server finds the client records of one resource group (an index on RBR.Clients, 6.1)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0040", "ADR-0032", "TM-0002" ]
supersedes: [ "ADR-0040" ]
superseded-by: ""
---

# Cluster SQL Server client records by resource group

## Context and Problem Statement

ADR-0040 (Accepted 2026-11-28) adds `IX_Clients_ResourceGroup ON RBR.Clients (ResourceGroup)` so that a coordinator's
reads of its group stop scanning every group's records. Implementing it (branch `agent/v6.1`, not released) included
measuring what SQL Server does with it, and the result contradicts the record's premise.

Measured on 2026-11-28, SQL Server 2022 CU14 (the integration tests' image): the statements as the code sends them
(`sp_executesql`, `@ResourceGroup varchar(100)`), statistics with `FULLSCAN`, rows with a 4-entry `Resources` value;
logical reads of `RBR.Clients` per statement:

| Rows (groups × nodes)   | Shape                                      | Group read | Keep-alive | Expiry `DELETE`, rows due |
|-------------------------|--------------------------------------------|-----------:|-----------:|--------------------------:|
| 720 (120 × 6)           | 6.0, no index                              |         12 |          2 |                        15 |
|                         | ADR-0040, `(ResourceGroup)`                | 12 (unused)|          2 |                        22 |
|                         | covering, `INCLUDE (…, LastKeepAlive, …)`  |          2 |          4 |                        34 |
|                         | clustered `(ResourceGroup, ClientId)`      |          3 |          4 |                        16 |
| 12,000 (2,000 × 6)      | 6.0, no index                              |        162 |          2 |                       165 |
|                         | ADR-0040                                   |         15 |          2 |                        35 |
|                         | covering                                   |          2 |          4 |                        34 |
|                         | clustered                                  |          3 |          4 |                        16 |
| 6,000 (120 × 50)        | 6.0, no index                              |         81 |          2 |                        84 |
|                         | ADR-0040                                   | 81 (unused)|          2 |                       179 |
|                         | covering                                   |          2 |          4 |                       310 |
|                         | clustered                                  |          4 |          4 |                       105 |

* At ADR-0040's own sizing (the enterprise chatbot, 120 groups of 6 nodes) the optimizer does not use the index: a
  seek plus one key lookup per node costs more than scanning the 12-page table. It is not used for large groups
  either (50 nodes), and helps only with many small groups. ADR-0040's table of rows visited assumed a seek that
  does not happen, and its locking argument falls with it.
* ADR-0040 rejected clustering by group because rebuilding the primary key is offline outside Enterprise, yet
  accepted an offline index build because the table is tiny. The same holds for the rebuild.
* The steady-state expiry `DELETE` (no row due) printed no I/O statistics in these runs and is not measured here.

This record decides the concern of ADR-0040 again, on that evidence, and would supersede it.

## Decision Drivers

* The group read (two to three per tick per coordinator, plus one per tick interval during a stop barrier) should
  cost a few pages at any number of groups and nodes.
* Keep-alives (one per node per tick, the most frequent write) should not write a second structure.
* Existing databases must keep working without the change; no node may depend on the table's physical shape.

## Considered Options

* **A. Keep ADR-0040:** `(ResourceGroup)`, nonclustered. Unused at the sizes above except many small groups.
* **B. Covering nonclustered index:** `(ResourceGroup) INCLUDE (ClientStatus, CoordinatorStatus, LastKeepAlive,
  FencingToken)`. 2 pages per group read at every size; every keep-alive also updates the index (4 reads instead of
  2, two structures written); the expiry delete is the dearest of all when rows are due (310 reads for 49 rows).
* **C. Cluster by group:** clustered index `CX_Clients_ResourceGroup (ResourceGroup, ClientId)`, primary key
  `ConsumersPK` kept on `ClientId` but nonclustered. 3–4 pages per group read at every size; a keep-alive seeks the
  key index then updates only the clustered row (4 reads, one structure written: `LastKeepAlive` is not in the key
  index); the cheapest expiry delete of the indexed shapes. Statements by `ClientId` (keep-alive, status, delete)
  read 2 pages more.
* **D. No index** (6.0): cost grows with every group in the database.

## Decision Outcome

Proposed: "C. Cluster by group", because it is the only shape measured to keep the group read at a few pages at all
three sizes while keep-alives still write a single structure, and its expiry delete stays the cheapest of the
indexed shapes. ADR-0040's index (A) has not been released, so nothing ships with it if this record is accepted.

The strongest argument against C: it changes the primary key's physical form, so the upgrade for an existing database
drops and recreates `ConsumersPK`. That is the riskiest kind of schema step (the table briefly has no primary key
inside the script's transaction), is offline outside Enterprise and Azure SQL, and is harder to reverse than dropping
an index. B gives an even cheaper read with a one-statement, online-capable upgrade, at the price of a second write on
every keep-alive. Both are small at one row per node. C is proposed because the keep-alive is the statement that runs
most; B is the fallback if the key change is judged too risky for operators.

Deployment (to be confirmed in review):

* New databases: `RebalancerTables.sql` creates `ConsumersPK` as `PRIMARY KEY NONCLUSTERED (ClientId)` and
  `CX_Clients_ResourceGroup` clustered on `(ResourceGroup, ClientId)`.
* Existing databases: optional `db/sqlserver/upgrade/6.1-cluster-clients-by-resource-group.sql`, run by the schema
  owner, in one transaction (`SET XACT_ABORT ON`): drop `IX_Clients_ResourceGroup` if present (from a pre-release
  build of ADR-0040), drop `ConsumersPK`, create the clustered index, add `ConsumersPK` nonclustered; idempotent
  (does nothing once `CX_Clients_ResourceGroup` exists). Offline outside Enterprise and Azure SQL; milliseconds at
  one row per node. Rollback script: the reverse, restoring the 6.0 shape.
* No code change: every statement filters by `ResourceGroup` or `ClientId` as today; no node depends on the shape.

### Consequences

* Good, because the group read and the expiry delete cost a few pages whatever the number of groups, and keep-alives
  keep writing one structure.
* Good, because nodes of any version run on either shape; the upgrade is optional.
* Bad, because the upgrade rebuilds the primary key, a riskier script than ADR-0040's single `CREATE INDEX`.
* Bad, because statements by `ClientId` read two more pages each (a key lookup).

### Confirmation

* `SqlServerSchemaTests`: the shipped tables have the clustered index and the nonclustered key; the upgrade script
  converts a 6.0 table and a table with ADR-0040's index, keeps every row, and runs twice without error; the rollback
  script restores the 6.0 shape.
* The SQL Server integration suites and `SqlServerLeastPrivilegeTests` pass on the new shape.
* The measurements above repeated on the final scripts and recorded in the 6.1.0 change record; the steady-state
  expiry delete measured too.
* On acceptance, a human sets ADR-0040 to `Superseded` with `superseded-by: ADR-0043`; the `agent/v6.1` commit that
  implements ADR-0040 is replaced before release.

## Sources

- `docs/adrs/0040-sql-server-index-of-client-records-by-resource-group.md` (the decision and its sizing)
- `docs/adrs/0032-no-foreign-key-from-client-records-to-resource-groups.md` (nothing references `ConsumersPK`)
- `docs/threat-models/TM-0002-sql-server-coordination.md` (the least-privilege role; no new grant)
- `db/sqlserver/RebalancerTables.sql`, `src/Rebalancer.SqlServer/Clients/ClientService.cs` (the statements)
