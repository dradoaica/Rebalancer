---
id: ADR-0040
status: Superseded
date: 2026-11-28
decides: "how SQL Server finds the client records of one resource group (an index on RBR.Clients, 6.1)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0029", "ADR-0030", "ADR-0032", "TM-0002", "PRB-0011" ]
supersedes: [ ]
superseded-by: "ADR-0043"            # dradoaica accepted ADR-0043 in session 2026-11-28
---

# SQL Server index of client records by resource group

## Context and Problem Statement

`RBR.Clients` has one index, its clustered primary key on `ClientId` (`db/sqlserver/RebalancerTables.sql`). The
coordinator reads its group's records (`WHERE ResourceGroup = @ResourceGroup AND (ClientStatus = 0 OR ClientStatus =
1)`, `ClientService.GetActiveClientsAsync`) two to three times per tick, and since PRB-0011 once per tick interval
during a stop barrier. Each read scans the whole table: every node of every group in the database. The PostgreSQL
schema has the index (`clients_resource_group ON rbr.clients (resource_group)`), and its comment names SQL Server's
scan as the one structural difference between the two (CR-0014).

This record decides whether, and how, the SQL Server schema gets the same index.

## Decision Drivers

* The group read should not grow with the number of groups sharing a database.
* Keep-alives (one `UPDATE … SET LastKeepAlive` per node per tick, the most frequent write) should not get dearer.
* Existing databases must keep working without a migration; no node may depend on the index.

## Considered Options

* **A. A nonclustered index on `(ResourceGroup)` alone:**
  `CREATE NONCLUSTERED INDEX IX_Clients_ResourceGroup ON RBR.Clients (ResourceGroup);`, the same structure as
  PostgreSQL's. The read seeks the group's rows and looks up the other columns in the clustered index (one lookup per
  node of the group).
* **B. As A, covering the read:** `INCLUDE (ClientStatus, CoordinatorStatus, LastKeepAlive, FencingToken)`. No
  lookups, but SQL Server maintains an index on every update of a column it contains, so each keep-alive also writes
  this index.
* **C. Cluster on `(ResourceGroup, ClientId)`:** the read is a range scan of the table itself, but the primary key must
  be dropped and rebuilt, and on editions other than Enterprise (and Developer / Evaluation) that is an offline
  operation that blocks the table while it runs.
* **D. No index:** document the scan; adequate for a few dozen rows.

## Decision Outcome

Chosen option: "A. A nonclustered index on `(ResourceGroup)` alone", because it turns the group read into a seek, keeps
keep-alives as they are (an `UPDATE` that changes only `LastKeepAlive` does not touch an index that does not contain
it), matches PostgreSQL, and is optional: no code depends on it, so nodes behave the same with or without it.

The strongest argument against A: `RBR.Clients` holds one row per node, so for small deployments the scan costs
microseconds and the index buys nothing measurable. How many groups users put in one database is not known from this
repository; the sizing below is an illustrative assumption, not measured user data.

**Sizing: an enterprise chatbot (assumed).** A multi-tenant assistant platform with 40 tenants and 3 workloads each
(conversation queues, document ingestion for retrieval, outbound notifications), so **120 groups** in one database,
6 nodes each: **720 rows** in `RBR.Clients`. Heartbeat 2 s, as in the quorum-queue chat example (tick 0.8 s). Each
coordinator runs two statements filtered by group per tick (`GetActiveClientsAsync` and the expiry `DELETE`), plus one
read per tick interval while a stop barrier waits (PRB-0011):

| Per second                        | Without the index (scan)      | With the index (seek)       |
|-----------------------------------|-------------------------------|-----------------------------|
| Group statements                  | 120 × 2 / 0.8 s = **300**     | 300                         |
| Client rows each statement visits | 720                           | 6                           |
| Rows visited                      | about **216,000**             | about **1,800** (120× fewer) |
| Keep-alives (one row each)        | 720 / 0.8 s = 900             | 900, index not written      |

The visited rows matter less than the locks. Under `READ COMMITTED` without row versioning (the default of SQL
Server; Azure SQL Database turns `READ_COMMITTED_SNAPSHOT` on by default) a scan takes a shared lock on each row it
visits, so every group's read can wait on the keep-alive of any node of any other group, about 900 writes per second
here; the expiry `DELETE` takes update locks as it scans, so it waits the same way and holds up keep-alives in turn.
With the seek, each statement visits only its own group's rows. A's cost is
small too: only a registration (the insert, or a re-registration
that rewrites `ResourceGroup`) and the deletion of a record write the index; keep-alives, status changes and grants
change no column it contains. It also makes the backends uniform. Small deployments lose nothing and shared ones like
the one sized above gain the most, so A is proposed.

Deployment:

* New databases: the statement is added to `db/sqlserver/RebalancerTables.sql`.
* Existing databases: an optional, idempotent `db/sqlserver/upgrade/6.1-clients-resource-group-index.sql`
  (`IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Clients_ResourceGroup' …) CREATE …`), run by the
  schema owner: the `rebalancer_node` role (`RebalancerLeastPrivilege.sql`) has no `ALTER` permission and needs
  none. On Standard, Web and Express the build is offline: it holds a lock that blocks writes to `RBR.Clients`,
  including keep-alives, for the duration of the build, which for a table of one row per node is milliseconds;
  `ONLINE = ON` is available on Enterprise and Azure SQL.
* Rollback: `DROP INDEX IX_Clients_ResourceGroup ON RBR.Clients;`.

### Consequences

* Good, because the group read no longer depends on the number of groups in the database, and the SQL backends have
  the same structure.
* Good, because the step is optional and reversible, needs no new grant, and keep-alives do not write the index.
* Bad, because the read now does one key lookup per node of the group (negligible at one row per node).
* Neutral: the integration suites create the schema from the shipped scripts, so they run with the index.

### Confirmation

* `SqlServerSchemaTests`: the index exists after the shipped scripts; the upgrade script runs twice without error and
  creates nothing the second time.
* The SQL Server integration suites and `SqlServerLeastPrivilegeTests` pass with the index.
* TM-0002 reviewed for the upgrade script (no new privilege for nodes); 6.1.0 release notes give the optional step.

## Sources

- `db/sqlserver/RebalancerTables.sql`, `db/sqlserver/RebalancerLeastPrivilege.sql`
- `db/postgresql/RebalancerTables.sql` (the PostgreSQL index and its comment)
- `src/Rebalancer.SqlServer/Clients/ClientService.cs` (`GetActiveClientsAsync`, `DeleteExpiredClientsAsync`,
  `KeepAliveAsync`)
- `examples/Rebalancer.RabbitMq.QuorumQueuesExample/README.md` (the chat example's 2 s heartbeat)
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md`, `docs/adrs/0030-postgresql-backend.md`
- `docs/adrs/0032-no-foreign-key-from-client-records-to-resource-groups.md` (the last change to this table)
- `docs/threat-models/TM-0002-sql-server-coordination.md` (the least-privilege role)
- `docs/problem-records/PRB-0011-rebalance-waits-at-least-five-seconds.md` (reads during a barrier)
- Microsoft Learn, "Editions and supported features of SQL Server 2022" and "Guidelines for online index operations"
  (online index operations by edition; read 2026-11-28)
