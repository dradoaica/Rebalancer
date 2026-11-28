# Migrating from 6.x to 7.0

7.0 has four kinds of change a host may need to act on: removed members, Redis record format, SQL Server name columns, and nullable annotations. A ZooKeeper host is affected only by the removed members and the annotations.

Decisions: [ADR-0044](../adrs/0044-nullable-annotations-on-the-public-api.md), [ADR-0045](../adrs/0045-remove-the-blocking-wait-and-clientstate-noprovider-in-7-0.md), [ADR-0046](../adrs/0046-cooperative-rebalancing-for-the-lease-based-backends.md), [ADR-0047](../adrs/0047-redis-client-records-as-native-hash-fields.md), [ADR-0048](../adrs/0048-unicode-group-and-resource-names-on-sql-server.md). Change record: [CR-0018](../change-records/CR-0018-release-7-0-0.md).

## Removed members (all backends)

| Removed in 7.0                                                       | Use instead                                                                                           |
|----------------------------------------------------------------------|-------------------------------------------------------------------------------------------------------|
| `SqlServerProvider.GetAssignedResources(CancellationToken)`          | `await client.WaitForAssignmentAsync(token)` (since 6.1; 6.1 warned `RBR0038`)                        |
| `PostgreSqlProvider.GetAssignedResources(CancellationToken)`         | the same                                                                                              |
| `RedisProvider.GetAssignedResources(CancellationToken)`              | the same                                                                                              |
| `ClientState.NoProvider`                                             | nothing: it could never be returned (a client rejects a null provider since 3.0); delete the `case` or comparison |

`ClientState`'s other members keep their values (`NotStarted = 1` … `Aborted = 5`), so code compiled against 6.x reads the same states. `0` is no longer a named state: a `ClientState` field nobody set holds `0`, which no `switch` case matches; the library always sets the state it reports.

## Redis and Valkey: upgrade every node of a group at once

A client record is now one hash field per attribute in the same key (`RBR:Clients:{group}`) instead of one JSON value per client. 6.x and 7.0 nodes cannot read each other's records, so a group cannot mix them:

- Stop every 6.x node of the group, then start the 7.0 nodes. Keys and the per-group ACL user do not change; no `ACL SETUSER` is needed.
- While both versions run, the group does not coordinate, and every node stops its handlers: a 7.0 coordinator refuses to act while the group has a 6.x record that is not stopped (`Waiting` or `Active`, however old: a 7.0 coordinator cannot tell a paused 6.x node to stop), with "Resource group … has client records of Rebalancer 6.x that are not stopped …"; a 6.x coordinator fails reading the 7.0 records ("Cannot deserialize …"). Each restarts after `RestartDelay` with `AutoRecoveryOnError`, or aborts without it. Rehearsed with a 6.1.0 and a 7.0.0 node in both orders: no resource held by both, and coordination resumed within about 2 s of the other version stopping.
- The record of a 6.x node that crashed, or was killed, blocks the group until it is deleted after the retention (10 × the keep-alive expiry by default). To resume sooner, once that node is certainly gone, delete its field: `HDEL RBR:Clients:{group} "\"<client id>\""` (6.x fields are the client id in double quotes). A 6.x node stopped cleanly deletes its own record.
- Going back to 6.x: stop every 7.0 node of the group, delete `RBR:Clients:{group}` (client records only; nodes register again when they start), then start the 6.x nodes. A 6.x node cannot read or expire 7.0 records, so one left by a crashed 7.0 node would keep a 6.x group from coordinating.
- 7.0 no longer moves 2.x client records (`Dictionary:RBR:Clients`) into the per-group hash. A group upgraded from 2.x has done that long ago; a group still on 2.x upgrades to 6.1 first.

## SQL Server: optional conversion to Unicode names

New databases created from `db/sqlserver/RebalancerTables.sql` store group and resource names as `NVARCHAR`: any Unicode name survives, a group has at most 100 characters and a resource name at most 350. An existing database keeps working as it is, with `VARCHAR` names (characters outside its code page stored as `?`), until its schema owner runs:

```
sqlcmd -d Rebalancer -i db/sqlserver/upgrade/7.0-unicode-names.sql
```

- One transaction, idempotent, for the 6.0 and the 6.1 table shape. It refuses to run while a resource name is longer than 350 characters.
- Outside Enterprise and Azure SQL it locks the tables while it runs (milliseconds at one row per node and resource).
- `7.0-unicode-names-rollback.sql` restores `VARCHAR`; it refuses while a name has characters `VARCHAR` cannot keep.
- 7.0 nodes read the name columns' type when they start and send names as `VARCHAR` to unconverted tables (an `NVARCHAR` parameter would turn the index seeks into scans there) and as `NVARCHAR` to converted ones. After converting, restart the 7.0 nodes: one started before keeps `VARCHAR` parameters, so its Unicode names would turn into `?`.
- 6.x and 7.0 nodes run on either form, so the conversion can come before, during or after the upgrade. Names outside the database's code page work only once every node runs 7.0 on the converted schema: 6.x nodes send names as `VARCHAR`, which turns those characters into `?`.

## Resource names with commas (SQL Server, PostgreSQL)

A resource whose name contains a comma now reaches its node whole ([PRB-0013](../problem-records/PRB-0013-resource-names-with-commas-are-split.md)). Lists without commas are stored as before, so 6.1 and 7.0 nodes can share a SQL Server or PostgreSQL group. **Until every node runs 7.0, do not add resources whose names contain a comma or start with `[`:** a 6.1 coordinator writes such a list in the comma form, which every node then reads split; a 7.0 coordinator writes it as JSON, which a 6.1 node splits into fragments (`["a`, `us`, `b"]`); and a fragment that equals another resource's name (`orders,us` next to `us`) is processed by two nodes.

## Rebalances move fewer resources (SQL Server, PostgreSQL, Redis)

The coordinator now keeps resources with the node that held them where the even split allows (ADR-0046, option A): a node joining takes only its share, a node leaving hands over only its own. The protocol is unchanged (every node still stops and restarts its handlers at each rebalance). A host that assumed which node gets which resource (6.x handed out contiguous slices of the sorted list) must not; no documented behaviour said so.

## Nullable annotations

Every package now carries nullable annotations. A host without `<Nullable>enable</Nullable>` sees nothing. A host with it may see new warnings where it treated a value as never null that can be null, or passed null where the library never accepted it. There is no binary change, so a host compiled against 6.x runs unchanged.

| Member                                                                 | Annotation                     | What to do                                                                 |
|------------------------------------------------------------------------|--------------------------------|----------------------------------------------------------------------------|
| `OnAbortedArgs.Exception`                                              | `Exception?`                   | An abort can come without an exception (e.g. an unknown shutdown reason)   |
| `OnChangeActions.AddOnAbortAction`, `OnAbortActions`                   | `Action<string, Exception?>`   | The same                                                                   |
| `RebalancerClient.OnAssignment`, `OnUnassignment`, `OnAborted`         | nullable events                | Nothing for `+=`; derived classes raising them use `?.Invoke`              |
| `LeaseResponse.Lease`, `Message`, `Exception`                          | nullable                       | A custom lease service sets `Lease` on `Granted` and `Denied` (now checked) |
| Provider constructors' `logger`, `leaseService`, `resourceService`, `clientService` | nullable (default `null`) | Nothing: null means the built-in one, as before                   |
| `MicrosoftRebalancerLogger(ILogger?)` | nullable | Nothing: a null logger logs nothing, as before |
| `ZooKeeperProvider` `logger`, `acl`, `authScheme`, `authData`          | nullable                       | Nothing: as documented                                                     |
| `IZooKeeperService.GetResourcesAsync(Watcher?, Watcher?)`, `EnsurePathAsync(string, byte[]?)` | nullable parameters | A custom implementation annotates the same (warning CS8767 otherwise) |

Defaults that change for code that creates these types itself (all were null): `AssignedResources.Resources` starts as an empty list; `ResourceGroup` of `Lease`, `Client` and the lease request types as `""`; in `Rebalancer.ZooKeeper`, `StopPhaseResult`'s members, `ResourcesZnode.Resources`, `ClientsZnode.ClientPaths` as empty, and `ResourceAssignment.Resource` / `ClientId` as `""`; a znode read without them yields the same empty values.

A custom `IClientService` (lease-based backends): since 7.0 the coordinator reads `AssignedResources` of the records `GetActiveClientsAsync` returns with `ResourcesGranted`, to keep resources in place (ADR-0046). The list must not be null; an empty one works, without keeping resources in place.
