---
id: PRB-0013
status: Closed
date: 2026-11-29
opened: 2026-11-28
owner: "dradoaica"
approved-by: [ "dradoaica" ]            # closure review; set by a human only (dradoaica, in session 2026-11-29)
severity: "High"            # raised from Medium by dradoaica (in session 2026-11-28): a split name can be processed by two nodes
depends-on: [ "ADR-0029", "ADR-0030", "ADR-0048" ]
---

# Problem record: resource names with commas are split (SQL Server, PostgreSQL)

## Summary

The SQL Server and PostgreSQL client services store a node's assigned resources as one text value, the names joined
with commas, and split it on commas when the node reads its record. A resource whose name contains a comma therefore
reaches its node as two or more resources with names that do not exist, and the resource itself is processed by no
one. Redis stores the list as JSON and is not affected; nor is a coordinator's own share, which it keeps in memory.

## Symptoms & impact

- **Symptoms:** a follower is assigned `orders` and `us` instead of `orders,us`; its handlers start for names that do
  not exist (a missing queue or bucket), and the real resource stays unprocessed while that node holds it.
- **Impact:** availability of that resource, and safety when a fragment is itself a resource of the group: with
  `orders,us` and `us`, the node assigned `orders,us` processes `us`, which another node holds (corrected after the
  independent review of 7.0, finding 2; the first version of this record said no resource is processed twice). Commas
  are legal in many resource names (RabbitMQ queue names, for example), and nothing documented the restriction.

## Timeline

| When       | Event                                                                                                    |
|------------|----------------------------------------------------------------------------------------------------------|
| 2026-11-28 | Found while researching ADR-0048 (`string.Join(",", …)` and `Split(',')` in both client services)         |
| 2026-11-28 | `SqlServerResourceNameTests`, `PostgreSqlResourceNameTests` on 6.1's code: "a node holds a name the group does not have: orders \| us" |
| 2026-11-28 | Fix on branch `agent/v7.0` (not released); the same tests pass                                           |
| 2026-11-28 | Severity raised from Medium to High by dradoaica after the independent review of CR-0018 (finding 2)      |
| 2026-11-28 | Released in 7.0.0 (`dd2015d`, release `v7.0.0`)                                                          |

## Evidence

- `tests/Rebalancer.IntegrationTests/ResourceNamesWithCommasScenario.cs`: two nodes, the resources `orders,eu` and
  `orders,us`, so the follower reads one of them back from its record.

## Root cause analysis

`ClientService.StartActivityAsync` wrote `string.Join(",", request.AssignedResources)` and `KeepAliveAsync` read it back
with `Split(',', RemoveEmptyEntries)` (SQL Server and PostgreSQL). The format cannot represent a comma inside a name,
and nothing escaped or rejected one.

### Contributing factors

- The text format was never written down as a contract; the README's limits for names covered the key length
  (PRB-0008) but not this.
- No test used a name with a separator character.

## Corrective actions

| Action                                                                                                                       | Owner     | Status                      |
|------------------------------------------------------------------------------------------------------------------------------|-----------|-----------------------------|
| `ResourceListText` writes 6.x's comma form when no name has a comma, a JSON array of strings otherwise, and reads both        | dradoaica | Done (`agent/v7.0`, 7.0.0)  |
| Release in 7.0.0 with its change record                                                                                      | dradoaica | Done (7.0.0, CR-0018)       |

Why this form: a list without commas is written byte for byte as 6.x writes it, so 6.1 nodes in a mixed SQL Server
group (ADR-0048 keeps those possible) read it unchanged; only a list with a comma, which 6.x already could not read,
becomes JSON. The one ambiguous input, a comma-joined list that would itself read as a JSON array of strings, is written
as JSON too, so every list reads back exactly (`ResourceListTextTests`).

## Preventive measures

- **Agent Governance:** N/A: a code defect found by reading the code.
- **Tests / automation:** `ResourceListTextTests` (round trip of awkward names, 6.x compatibility);
  `SqlServerResourceNameTests` and `PostgreSqlResourceNameTests` fail on 6.1's code and pass with the fix.
- **Monitoring / alerts:** none.
- **Runbooks / docs:** 7.0.0 release notes and migration guide: until every node of a group runs 7.0, no resource name
  may contain a comma or start with `[`. A 6.1 coordinator writes the comma form, which 7.0 nodes read split too; a 7.0
  coordinator writes JSON, which a 6.1 node splits into fragments; and a 6.1 list that reads as a JSON array (one
  resource named `["a"]`) reads differently on 7.0.
- **Decision records:** none: the record's format for comma-free lists is unchanged.

## Known errors / workarounds

Until 7.0: avoid commas in resource names on SQL Server and PostgreSQL.

## Closure

- **Closed:** 2026-11-29, closure reviewed and approved by dradoaica, with the agent-governance N/A as drafted; fixed in 7.0.0 (CR-0018).
- **Resolution summary:** the SQL Server and PostgreSQL client services joined a node's resource list with commas and split it on commas, so a name with a comma reached its node as fragments: availability of that resource, and two nodes processing one resource when a fragment is another resource's name. Since 7.0.0, `ResourceListText` writes 6.x's comma form when no name has a comma (so mixed 6.1 / 7.0 groups keep working) and a JSON array of strings otherwise, and reads both. In a mixed group, names with a comma or starting with `[` stay unsafe until every node runs 7.0 (release notes, migration guide).
- **Preventive action verification:** `ResourceListTextTests` (round trips of awkward names, 6.x compatibility) and `SqlServerResourceNameTests` / `PostgreSqlResourceNameTests` (fail on 6.1's code, pass on 7.0) ran in "Tests" on `dd2015d` and in the release run. Agent governance: N/A for the defect (found by reading the code). For dradoaica to decide at this review: the first version of this record stated an impact ("not safety") without evidence, which the independent review refuted, as it did PRB-0012's "no safety effect" claim in 6.1; both were caught by an existing control (the pre-MR independent review), so no rule is proposed here.

## Sources

- `src/Rebalancer.SqlServer/Clients/ClientService.cs`, `src/Rebalancer.PostgreSql/Clients/ClientService.cs`
- `src/Rebalancer.LeaseCoordination/Clients/ResourceListText.cs`
- `docs/adrs/0029-shared-coordination-project-for-sqlserver-and-redis.md`, `docs/adrs/0030-postgresql-backend.md`
- `docs/adrs/0048-unicode-group-and-resource-names-on-sql-server.md` (mixed SQL Server groups)
