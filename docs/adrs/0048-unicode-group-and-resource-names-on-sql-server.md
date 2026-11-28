---
id: ADR-0048
status: Accepted
date: 2026-11-28
decides: "how the SQL Server backend stores and sends resource group and resource names so that any Unicode name survives (7.0)"
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # set by a human only (dradoaica, in session 2026-11-28)
decision-makers: [ "dradoaica" ]
consulted: [ ]
informed: [ ]
depends-on: [ "ADR-0032", "ADR-0043", "PRB-0008", "TM-0002" ]
supersedes: [ ]
superseded-by: ""
---

# Unicode group and resource names on SQL Server

## Context and Problem Statement

The SQL Server tables store names as `VARCHAR`: `RBR.ResourceGroups.ResourceGroup VARCHAR(100)`,
`RBR.Resources.ResourceName VARCHAR(1000)`, `RBR.Clients.ResourceGroup VARCHAR(100)` and the assigned resources in
`RBR.Clients.Resources VARCHAR(MAX)`; the client services send them as `SqlDbType.VarChar` parameters. Under the
default collation `SQL_Latin1_General_CP1_CI_AS` a `VARCHAR` holds code page 1252 only, and every other character is
stored as `?`.

Checked on 2026-11-28 (SQL Server 2022 CU14, the shipped tables, default collation):

* The groups `N'订单'` and `N'账单'` are both stored as `??`: the second insert fails with a primary-key violation, so
  two groups whose names differ only in non-Latin characters cannot both exist.
* The resource `N'队列-ü-1'` is stored as `??-ü-1` (`0x3F3F2DFC2D31`; `ü` is in code page 1252 and survives), and
  `N'仓库-ü-1'` collides with it. A host whose queue is named `队列-ü-1` would be assigned `??-ü-1`, a name that does
  not exist.

PostgreSQL stores `varchar` in the database encoding (UTF-8 in a default installation; unverified per deployment –
please confirm) and Redis stores bytes, so neither loses characters. The 900-byte key limit of
`QueuesPK` (group plus resource name, PRB-0008) is documented in bytes.

This record decides how SQL Server stores and sends names.

## Decision Drivers

* Any name a host can use for a resource (queue, file share, bucket) must arrive unchanged at the node assigned it.
* Two distinct names must stay distinct.
* Existing databases keep working; the change to them is an optional, reversible script, as for ADR-0043.

## Considered Options

* **A. `NVARCHAR`:** the name columns become `NVARCHAR` (`ResourceGroup NVARCHAR(100)`, `ResourceName NVARCHAR(350)`,
  `Resources NVARCHAR(MAX)`), the parameters `SqlDbType.NVarChar`. Two bytes per character (four for characters
  outside the Basic Multilingual Plane): with a 100-character group the resource name fits the 900-byte key up to 350
  characters, against the 900 − group bytes of ASCII today. Converting an existing database alters key columns, so the
  upgrade script drops and recreates `QueuesPK`, `ResourceGroupsPK`, `FK_Resources_ResourceGroups` and ADR-0043's
  clustered index in one transaction.
* **B. A UTF-8 collation, keeping `VARCHAR`** (`Latin1_General_100_CI_AS_SC_UTF8`, SQL Server 2019 and later): one to
  four bytes per character, ASCII unchanged in size. The parameters must still carry Unicode (`NVarChar`), and how
  SqlClient sends a `VarChar` parameter to a UTF-8 column is unverified – please confirm; only SQL Server 2022 is
  tested here.
* **C. ASCII (or code page 1252) only, enforced:** reject a group or resource name with a character the column cannot
  store, with a clear error at start and when resources are read, and document it. No schema change.

## Decision Outcome

Proposed: "A. `NVARCHAR`", because it stores every name on every supported SQL Server edition and version, with
parameters SqlClient already handles, and its cost (key bytes per character) is fixed and documentable.

The strongest argument against A: names today are usually ASCII (queue and bucket names often are), so A doubles the
key size of every row and changes three keys for a case nobody has reported; B keeps ASCII rows the same size and C
costs nothing but a check. A is proposed for 7.0 because silent corruption (`?`) and collisions are worse than any
size cost, and B depends on a SqlClient behaviour not yet verified. No 6.x minor is planned (dradoaica, in session
2026-11-28), so there is no stopgap release for 6.x: until 7.0, SQL Server hosts must keep group and resource names
within code page 1252, and the README states that limitation now (a documentation change, no release); C's check is
not adopted, because A makes it unnecessary in 7.0.

Outline (to be confirmed in review):

* `RebalancerTables.sql` with `NVARCHAR` columns; `db/sqlserver/upgrade/7.0-unicode-names.sql` and its rollback, both
  in one transaction (`XACT_ABORT`), idempotent, run by the schema owner; offline outside Enterprise and Azure SQL,
  milliseconds at one row per node and resource.
* Parameters `NVarChar` in `ClientService`, `ResourceService` and `LeaseService`; the documented key limit becomes
  "450 characters for group and name together" (PRB-0008's README text).
* Mixed groups during the upgrade: a 6.x node sends `VarChar` parameters to `NVARCHAR` columns, which SQL Server converts
  (ASCII names keep working; the comparison may cost an implicit conversion, unverified for the plan).

### Consequences

* Good, because any Unicode name survives and distinct names stay distinct.
* Bad, because each name takes two bytes per character, and the upgrade script rebuilds three keys and an index.
* Bad, because the resource name's maximum length falls from about 900 ASCII characters (with a short group) to 350.

### Confirmation

* `SqlServerSchemaTests`: the two groups and two resources above are stored and read back unchanged; the upgrade and
  rollback scripts keep every row and run twice.
* The SQL Server suites and `SqlServerLeastPrivilegeTests` pass on the new columns; a mixed 6.x / 7.0 group with ASCII
  names assigns correctly on the converted schema.
* TM-0002 reviewed for the upgrade script (no new privilege for nodes).

## Sources

- `db/sqlserver/RebalancerTables.sql` (the columns), `src/Rebalancer.SqlServer/Clients/ClientService.cs`,
  `src/Rebalancer.SqlServer/Resources/ResourceService.cs` (the `VarChar` parameters)
- `db/postgresql/RebalancerTables.sql` (the PostgreSQL columns)
- `docs/adrs/0032-no-foreign-key-from-client-records-to-resource-groups.md` (the keys and constraints of the tables)
- `docs/adrs/0043-cluster-sql-server-client-records-by-resource-group.md` (the clustered index the upgrade rebuilds)
- `docs/problem-records/PRB-0008-resource-key-can-exceed-sql-server-index-limit.md` (the 900-byte key)
- `docs/threat-models/TM-0002-sql-server-coordination.md` (the least-privilege role)
