---
# Required metadata (see docs/user-stories/README.md). Keep keys; fill values.
id: US-NNNN                # NNNN = the number in this file's name
status: Draft              # Draft | Ready | In progress | Done | Canceled
date: YYYY-MM-DD           # date of the last status change
owner: ""                  # who implements it; set when status becomes In progress
approved-by: [ ]            # readiness approval; set by a human only
priority: ""               # e.g., Must | Should | Could
ssdlc-phase: Planning      # Planning | Design | Coding | Testing | Release | Maintenance
depends-on: [ ]             # identifiers, e.g., [ADR-0003, SDP-orders]
---

# User story: {short title}

## Story

**As a** {role}  
**I want** {capability}  
**So that** {outcome / value}

## Context

{Why now, constraints, links to incidents or decisions.}

## Acceptance criteria

1. {Testable criterion}
2. {Testable criterion}

## Test plan

| Criterion | How it is tested (unit, contract, end-to-end, or manual) | Where / by whom                               |
|-----------|----------------------------------------------------------|-----------------------------------------------|
| 1         | {level, and the failure case it also covers}             | {test path, or the person for a manual check} |
| 2         | {level, and the failure case it also covers}             | {test path, or the person for a manual check} |

## Non-goals

- {What this story explicitly does not cover}

## Dependencies

- Decision records: `docs/adrs/…` (if any)
- Other stories / services: {links}

## Security & compliance

{Threats, data classification, PII, AuthZ—or "None / N/A" with rationale.}

## Definition of ready

- [ ] Governing ADR referenced and `Accepted` on the shared trunk (or marked "N/A - non-architectural")
- [ ] Acceptance criteria are testable, unambiguous, and numbered
- [ ] The test plan covers every acceptance criterion
- [ ] Security & compliance considerations addressed
- [ ] Dependencies and non-goals are explicitly identified

## Definition of done

- [ ] Acceptance criteria met
- [ ] Every check in the test plan passes
- [ ] Docs and runbooks (`docs/runbooks/`) updated if needed
- [ ] Traceable to change record (if released) - `docs/change-records/…`

## Sources

- {ADR, SDP, change record, or spec paths}
