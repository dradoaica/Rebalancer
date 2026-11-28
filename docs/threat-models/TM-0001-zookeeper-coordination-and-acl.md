---
id: TM-0001
status: Accepted
date: 2026-10-18
scope: "Rebalancer.ZooKeeper provider and its znodes, including its ACL and credential handling"
owner: "dradoaica"
approved-by: [ "dradoaica" ]
depends-on: [ "ADR-0003", "ADR-0010", "ADR-0011", "ADR-0012", "ADR-0018", "US-0007", "CR-0001", "CR-0003", "ADR-0022", "ADR-0023", "CR-0007", "ADR-0041", "ADR-0042" ]
supersedes: [ ]
superseded-by: ""
---

# Threat model: ZooKeeper coordination backend and znode ACLs

## Summary

Nodes of a resource group coordinate only through a ZooKeeper ensemble. Leader election, rebalancing status, barriers
and the assignment table all live in znodes. Whoever can write those znodes controls which node processes which
resource. Before ADR 0006 every znode was created with `OPEN_ACL_UNSAFE`. Network access to the ensemble was therefore
the only control, and any reachable client could change assignments, stop rebalancing, or impersonate a node.

ADR 0006 adds opt-in digest authentication and ACLs. They protect the znodes the provider creates, but not the znodes
the operator creates: the root, the group node, and the `resources` node with its children. The `resources` node
matters most, because its data holds the assignment table.

**Revision 2 (3.0.0, CR-0003).**

- Since 3.0 every ZooKeeper entry point requires credentials or an explicit `OPEN_ACL_UNSAFE` (ADR-0011), so an open
  ensemble is now a deliberate, visible choice, not a default.
- ADR-0010 (2.1.0) logs a warning when the operator-created group or `resources` znode is open although credentials
  are configured.
- One path is outside these checks: a caller-supplied `IZooKeeperService` (ADR-0012) decides its own ACLs.
- The 2.x ACL support decided in ADR 0006 is now recorded in ADR-0018.

**Revision 3 (4.1.0, CR-0007; accepted by dradoaica, 2026-10-19):** telemetry and health checks (ADR-0022, ADR-0023).

- **New data flow out of the process:** metrics and traces carry `rebalancer.backend`, `rebalancer.group` and, on
  the rebalance activity, `rebalancer.epoch` (the coordinator epoch). Resource names, node identifiers, connection strings and credentials are never
  emitted (verified by the ZooKeeper telemetry tests, which fail on a resource name in any tag). Threat: whoever reads
  the telemetry backend learns group names, how often groups rebalance and coordinators change. Risk: **Low**; group
  names are deployment-chosen labels. Mitigation: treat the telemetry backend as Internal data; drop or hash the group
  tag in the collector where group names are sensitive.
- **Health check output** carries only a state and a short reason (no resource names or connection details); it reads
  in-process state and never calls ZooKeeper.

## System context and boundaries

- **In scope:** `ZooKeeperProvider`, `ZooKeeperService`, the znodes under `{root}/{group}`, the session credentials (`authScheme` / `authData`), and the DI registration (`AddRebalancerZooKeeper`).
- **Out of scope:** ZooKeeper server hardening (TLS, SASL/Kerberos, quorum authentication, OS hardening); the resources
  themselves (e.g., RabbitMQ queues); the SQL Server and Redis backends (no threat model yet).
- **Assumptions:**
    - All nodes of one resource group run the same Rebalancer version and use the same credentials.
    - The application hosting a node is trusted: it holds the credentials and runs the resource handlers.
    - The digest scheme is used as documented ("user:password"). Its credentials travel in clear text unless the
      client-to-server connection is encrypted.
- **Trust boundaries:**
    1. Application process ↔ ZooKeeper ensemble (network).
    2. Rebalancer nodes ↔ other ZooKeeper clients that share the ensemble (operators, tools, other applications).
    3. Operator provisioning (creating the group and resource znodes) ↔ runtime nodes.

## Asset and data classification

| Asset / Data                                                                 | Classification | Notes                                                                                    |
|------------------------------------------------------------------------------|----------------|------------------------------------------------------------------------------------------|
| Assignment table (`{group}/resources` znode data)                            | Confidential   | Integrity-critical: decides which node processes which resource                          |
| Resource list (`{group}/resources/*` children)                               | Internal       | Integrity-critical: adding or removing children adds or removes work                     |
| Coordination state (`clients/c_*`, `epoch`, `status`, `stopped/*`, barriers) | Internal       | Integrity- and availability-critical: leader election, fencing (epoch), barrier progress |
| Session credentials (`authData`)                                             | Restricted     | Secret; grants full control of the group's provider-created znodes                       |
| Node identifiers and resource names in logs                                  | Internal       | May reveal topology                                                                      |

## Data flows

1. Node → ZooKeeper session (TCP) → ensemble – connect, then `addAuthInfo(authScheme, authData)` when configured.
2. Node → `create` → `{group}/clients/c_<seq>` (ephemeral sequential) – registration and leader election.
3. Node → `create` (if missing) → `{group}/clients`, `epoch`, `status`, `stopped`, `resources` – created with the
   configured ACL. A znode that already exists keeps its ACL.
4. Coordinator → `setData` → `epoch` (fencing), `status` (GlobalBarrier), `resources` (assignment table, versioned).
5. Followers → `getData` / watches → `status`, `resources` – read their assignment.
6. Followers → `create` / `delete` → `stopped/<id>` (GlobalBarrier) or `resources/<r>/barrier` (ResourceBarrier).
7. Operator / tooling → `create` / `delete` → `{root}`, `{group}`, `{group}/resources`, `{group}/resources/<r>` –
   provisioning, outside the provider's ACL.

## Threat analysis (STRIDE)

### Spoofing

- Threat: a client that is not part of the group registers under `clients` and wins or influences leader election.
- Affected flow/asset: flows 2, 4; coordination state.
- Mitigation (s): ACL overload with digest auth (ADR 0006). Only sessions with the group's credentials can create
  children under a provider-created `clients` znode.
- Risk: **High** with an open ACL (in 3.0 only by explicit opt-out); **Low** with ACLs, if `clients` was created by a
  credentialed node.

### Tampering

- Threat T1: rewrite the assignment table so that two nodes process the same resource, or none does.
- Affected flow/asset: flow 4; `resources` znode data.
- Mitigation (s): provider ACLs only help if the `resources` znode was created by a credentialed node or secured with
  `setAcl`. Operators usually pre-create `resources` to list resource children, so it often keeps an open ACL.
- Risk: **High** whenever `resources` has an open ACL, **even with the ACL feature enabled**. **Low** once
  `resources` is secured with the group's credentials.
- Threat T2: add or remove resource children, changing the set of work.
- Mitigation (s): same as T1; secure `resources` with the group's credentials.
- Risk: **Medium**.
- Threat T3: rewrite `epoch` or `status` to defeat fencing or stall barriers.
- Mitigation (s): ACLs on provider-created znodes.
- Risk: **High** without ACLs; **Low** with ACLs.

- Threat T4 (revision 2): a caller-supplied `IZooKeeperService` (ADR-0012) creates znodes with whatever ACL it chooses,
  including an open one. Neither the "credentials or explicit ACL" rule (ADR-0011) nor the open-znode warning (ADR-0010)
  applies to it.
- Mitigation (s): XML documentation, README and release notes state that the service owns its ACLs; the constructor is
  meant for test doubles and specialized connection handling.
- Risk: **Low** for the built-in service (not affected); **Medium** where a custom service is used in production
  without an ACL review.

### Repudiation

- Threat: an unauthorized change to assignments cannot be attributed.
- Mitigation (s): ZooKeeper has no per-change audit by default. With digest ACLs the writing identity is at least
  limited to holders of the group's credentials. Shared credentials mean nodes cannot be told apart.
- Risk: **Medium**. Accepted for a coordination library; audit belongs to the ensemble (server audit logging, where
  available; unverified – please confirm for the deployed ZooKeeper version).

### Information Disclosure

- Threat I1: anyone with ensemble access reads resource names, node identifiers and assignments.
- Mitigation (s): ACLs. With `CREATOR_ALL_ACL`, read access needs the credentials. ZooKeeper 3.8 also requires
  read permission to read a znode's ACL (verified 2026-10-18).
- Risk: **Low to Medium**, depending on how sensitive resource names are.
- Threat I2: digest credentials are disclosed on the network or in configuration.
- Mitigation (s): encrypt client-to-server traffic (out of scope here); load `authData` from a secret store; never log it.
  Rebalancer does not log `authData`.
- Risk: **Medium** without transport encryption.

**Revision 4 (6.1, ADR-0042; accepted by dradoaica, 2026-11-28):** the ZooKeeper client library as a dependency risk.

- **The transport is an unmaintained library.** `ZooKeeperNetEx` 3.4.12.4 (sessions, watches, ACLs, digest auth) has
  had no commit since 2020-02 and no release since 2019-10; a connection-loss fix (#54) waits unmerged, and the NuGet
  assembly is an unoptimised Debug build (#53). Every other .NET ZooKeeper package wraps the same code (ADR-0042). A
  defect or vulnerability in it has no upstream to fix it. Threat D3 below.
- **No change to trust boundaries, assets or data flows:** the library already sat inside the process boundary in
  revisions 1–3; this revision records the risk of relying on it and the controls ADR-0041 and ADR-0042 add.

### Denial of Service

- Threat D1: delete or flood `clients`, `stopped` or barrier znodes to stall rebalancing indefinitely.
- Mitigation (s): ACLs on provider-created znodes; ensemble quotas and network isolation.
- Risk: **High** without ACLs; **Low** with ACLs.
- Threat D2: misconfigured credentials (nodes with different credentials) make nodes fail with `NoAuth` and abort.
- Mitigation (s): operator notes in `src/Rebalancer.ZooKeeper/README.md` (same credentials on every node); the
  change record requires all nodes to run the new version before ACLs are enabled.
- Risk: **Medium** (operational).
- Threat D3 (revision 4): a defect in the unmaintained client library (connection loss, watches, session handling)
  stalls or aborts a group's nodes, or a vulnerability reported in it stays unpatched. The ACL and digest code paths
  are the library's too, so a flaw there would also weaken the Spoofing and Tampering controls above.
- Mitigation (s): ADR-0042's revisit triggers (a reported vulnerability, a smoke-run failure, a defect traced to the
  library, .NET dropping `netstandard2.0`), each answered preferably by a fork (Apache-2.0); the dependency scan before
  every release (ADR-0041); the ZooKeeper smoke run on every pull request (ADR-0041; 18/18 on 3.8.8 and 3.9.7 on
  2026-11-28); the library is confined to `Zk/ZooKeeperService.cs` behind `IZooKeeperService` (ADR-0012).
- Risk: **Medium**: no known vulnerability or open defect in this backend today, but no upstream response if one
  appears; the time to a fix is the time to build and test a fork.

### Elevation of Privilege

- Threat: a node with the group's credentials can control every znode of the group, including other nodes'.
- Mitigation (s): none within one group. All nodes share one identity by design (`CREATOR_ALL_ACL` requires it).
  Use separate credentials per resource group to contain a compromised application.
- Risk: **Medium**. Accepted: a compromised node can already mishandle the resources it is assigned.

## Controls mapping

| Threat / Risk                                   | Control (design or runtime)                                                                   | Evidence / Reference                                                                                                                    |
|-------------------------------------------------|-----------------------------------------------------------------------------------------------|-----------------------------------------------------------------------------------------------------------------------------------------|
| Spoofing / tampering of provider-created znodes | Digest auth + `CREATOR_ALL_ACL` via the ACL overloads; since 3.0 an open ACL must be explicit | ADR-0018, ADR-0011; `tests/Rebalancer.IntegrationTests/ZooKeeper/AclTests.cs`, `tests/Rebalancer.UnitTests/DeprecationContractTests.cs` |
| Tampering of the assignment table (`resources`) | Create `resources` with the group's credentials, or `setAcl` it before starting secured nodes | `src/Rebalancer.ZooKeeper/README.md` (operator notes); detected and logged once per session (ADR 0010), **not enforced**                |
| Credential disclosure                           | Secret store for `authData`; transport encryption at the ensemble                             | README operator notes; deployment responsibility                                                                                        |
| Misconfiguration DoS                            | Same credentials on every node; all-nodes-first upgrade before enabling ACLs                  | CR-0001 (Implementation plan, step 5)                                                                                                   |
| Caller-supplied service with open ACLs (T4)     | Documented ownership of ACLs by the custom service; review before production use              | ADR-0012; `src/Rebalancer.ZooKeeper/README.md`; release notes 2.2.0                                                                     |
| Unmaintained client library (D3, revision 4)    | Revisit triggers, fork preferred; dependency scan per release; smoke run per pull request     | ADR-0042, ADR-0041; `.github/workflows/` (once ADR-0041 is implemented)                                                                 |

## Residual risk and acceptance

- Residual risks after mitigations:
    - **Telemetry exports group names** (revision 3): accepted as Low; filter in the collector if needed.
    - ~~**ACLs stay opt-in.**~~ Resolved in 3.0 (ADR-0011): an open ACL must be passed explicitly. Deployments that do so
      keep every High risk above, by their own choice.
    - **A caller-supplied `IZooKeeperService` is not checked** (T4, ADR-0012).
    - **The library does not secure or check the operator-created `resources` znode,** which holds the assignment
      table. A deployment can enable ACLs and still have world-writable assignments.
    - **No per-node identity or audit trail** within a resource group.
    - **The client library has no maintainer** (D3, revision 4): accepted as Medium by the service owner; the controls
      detect a problem, they do not fix the library.
- Follow-ups of revision 1, both decided and implemented:
    1. Warn when `{group}/resources` or the group node is open although credentials are configured: ADR-0010 (2.1.0).
    2. Credentials or an explicit ACL by default: ADR-0011 (deprecation 2.2.0, removal 3.0.0).
- Decision: revision 1 accepted by dradoaica (maintainer, service owner and security / architecture reviewer) on
  2026-10-18. Revision 2 accepted by dradoaica (in session 2026-10-19; also recorded in
  commit `e868155` of 2026-10-18). Revision 4 accepted by dradoaica (in session 2026-11-28).

## Dependencies and follow-ups

- Required ADRs: `docs/adrs/0018-opt-in-zookeeper-acls-in-2x.md` (2.x ACL support, from superseded ADR 0006),
  `docs/adrs/0010-warn-on-open-operator-znodes-when-acls-are-configured.md`,
  `docs/adrs/0011-zookeeper-acls-by-default-in-next-major-version.md`,
  `docs/adrs/0012-zookeeper-provider-entry-point-for-a-custom-service.md` (all Accepted).
- Required SDPs: N/A (library).
- Change records to implement mitigations: `docs/change-records/CR-0001-coordination-safety-and-provider-ownership.md`,
  `docs/change-records/CR-0003-release-3-0-0.md`.
- Runbooks / monitors: "Runbook: create or secure a resource group's znodes" in `src/Rebalancer.ZooKeeper/README.md`
  (ZooKeeper CLI `addauth` + `create` / `setAcl`; verified with ZooKeeper 3.8 on 2026-10-19).

## Approvals

| Role                                 | Name      | Date       |
|--------------------------------------|-----------|------------|
| Service owner (revision 1)           | dradoaica | 2026-10-18 |
| Security / architecture (revision 1) | dradoaica | 2026-10-18 |
| Service owner (revision 2)           | dradoaica | 2026-10-19 |
| Security / architecture (revision 2) | dradoaica | 2026-10-19 |
| Service owner (revision 3)           | dradoaica | 2026-10-19 |
| Security / architecture (revision 3) | dradoaica | 2026-10-19 |
| Service owner (revision 4)           | dradoaica | 2026-11-28 |
| Security / architecture (revision 4) | dradoaica | 2026-11-28 |

## Sources

- ADRs: `docs/adrs/0003-zookeeper-barriers-leader-election-and-rebalancing-modes.md`,
  `docs/adrs/0010-warn-on-open-operator-znodes-when-acls-are-configured.md`,
  `docs/adrs/0011-zookeeper-acls-by-default-in-next-major-version.md`,
  `docs/adrs/0012-zookeeper-provider-entry-point-for-a-custom-service.md`,
  `docs/adrs/0018-opt-in-zookeeper-acls-in-2x.md`,
  `docs/adrs/0041-publish-on-a-github-release-after-the-integration-suites.md` (revision 4),
  `docs/adrs/0042-zookeeper-client-library.md` (revision 4)
- SDP: N/A
- Related user stories: `docs/user-stories/US-0007-coordinate-via-zookeeper-with-barrier-mode.md`
- Change records: `docs/change-records/CR-0001-coordination-safety-and-provider-ownership.md`
- Code: `src/Rebalancer.ZooKeeper/Zk/ZooKeeperService.cs` (`InitializeGlobalBarrierAsync`,
  `InitializeResourceBarrierAsync`, `EnsurePathAsync`, `SetResourcesAsync`)
- External standards: STRIDE (Microsoft threat modeling); OWASP ASVS V4 (access control) – mapping to specific control
  IDs not done (not required: decided by dradoaica 2026-10-19; chapter-level references suffice for a library)
