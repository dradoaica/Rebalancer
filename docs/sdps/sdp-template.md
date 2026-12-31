---
# Required metadata (see docs/sdps/README.md). Keep keys; fill values.
id: SDP-service-name       # matches this file's name without .md
status: Draft              # Draft | Proposed | Accepted | Retired
date: YYYY-MM-DD           # date of the last status change
version: "0.1"
owner: ""                  # service owner
approved-by: [ ]            # set by a human only
depends-on: [ ]             # identifiers, e.g., [ADR-0003, TM-0002]
---

# Service Design Package: {service name}

## Service overview

**Purpose:** {what this service does}  
**Consumers:** {humans, systems, other services}  
**Scope (in):** {…}  
**Scope (out):** {…}

## Functional requirements

1. {Requirement}
2. {Requirement}

## Non-functional requirements

| Area               | Target / note |
|--------------------|---------------|
| Availability / SLO |               |
| Latency            |               |
| Throughput         |               |
| Data retention     |               |
| RPO / RTO          |               |

## Dependencies

- **Upstream:** {services, queues, data stores}
- **Downstream:** {who depends on this service}
- **External:** {vendors, SaaS}

## Security & privacy

- **Data classes:** {e.g., public / internal / confidential}
- **Authentication / authorization:** {model}
- **Secrets:** {where stored, rotation}
- **Compliance:** {if any}
- **Threat model:** `docs/threat-models/…` (reference accepted model covering this service)

## Interfaces

- **APIs / events:** {links to specs, OpenAPI, schemas}
- **SLAs for consumers:** {…}

## Operations

- **Runbooks:** {paths in `docs/runbooks/`, or "to be created"}
- **Monitoring & alerting:** {metrics, dashboards, on-call}
- **Capacity & scaling:** {…}

## Transition & lifecycle

- **Deployment model:** {e.g., blue/green, canary}
- **Rollback:** {…}
- **Decommission:** {…}

## Approvals

| Role                                  | Name | Date |
|---------------------------------------|------|------|
| Service owner                         |      |      |
| Security / architecture (if required) |      |      |

## Sources

- `docs/adrs/…` (if any)
- Threat models: `docs/threat-models/…`
- Related user stories: `docs/user-stories/…`
