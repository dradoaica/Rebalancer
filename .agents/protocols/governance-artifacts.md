# Governance artifacts: what to draft, and who drafts it

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

## Governance decision tree (what to draft when)

If a required artifact is missing, **you** draft it under the matching persona. More than one answer can be yes; draft
every artifact that applies:

- **Is this a new or changed decision that is expensive to reverse?**
    - Yes → **Draft a decision record** (typically an ADR) in `docs/adrs/` (blocking gate).
- **Is this a new user-facing capability with no `Ready` story?**
    - Yes → **Draft a user story** in `docs/user-stories/`.
- **Does it affect security posture (authentication, authorization, secrets, sensitive data, network exposure)?**
    - Yes → **Draft or update a threat model** in `docs/threat-models/`.
- **Is this proposing a change to an existing service / process with operational risk?**
    - Yes → **Draft a change record** in `docs/change-records/` (include rollback plan).
- **Is this defining or changing a service offering (SLAs, support model, transition plan)?**
    - Yes → **Draft an SDP** in `docs/sdps/`.
- **Is this recurring pain, incidents, or "unknown root cause" quality/security issues?**
    - Yes → **Draft a problem record** in `docs/problem-records/`.
- **Does it add or change a procedure that a person runs in operations?**
    - Yes → **Draft or update a runbook** in `docs/runbooks/`.
- **Is this the first Tier 1–2 work on an existing codebase, with no system map?**
    - Yes → **Map it first** with `.agents/commands/cmd-map-existing-code.md`.
- **Is it small, reversible, and purely editorial (typos, formatting) with no semantic change?**
    - Yes → Proceed, but still cite the files you changed.

When in doubt between decision record vs. change record:

- **Decision record** decides *what/why* (architecture/approach, immutable once accepted).
- **Change record** governs *execution* (approvals, scheduling, rollback).

## Decision-record gate (triggers and workflow)

Any architectural or significant technical decision requires a decision record **before** implementation begins. Each
trigger below is also a "significant output" that must be traceable:

- Choice of architecture, framework, library, or platform.
- Data model, schema, or configuration schema design.
- API contract or protocol selection.
- Security control (authentication, authorization, secrets, cryptography, network exposure).
- Infrastructure topology or deployment strategy.
- Any decision that would be expensive to reverse.

**Workflow (mandatory):**

1. **You** draft the record from the templates in `docs/adrs/`, under the appropriate architect persona.
2. Set status to **Proposed** and surface it for **human review** in its own MR/PR. **No implementation starts until
   the human approves it.**
3. On approval, the **human** sets `status: Accepted` and `approved-by`, and the MR/PR is merged to the shared trunk
   (see `.agents/protocols/multi-human-collaboration.md`). Only then is it binding.
4. All later implementation artifacts cite the decision record identifier.
5. Decision records are immutable once accepted. If a decision changes, create a new superseding record.

## Artifact ownership (personas)

Use the persona files in `.agents/agents/` for role-specific constraints.

| Persona (file in `.agents/agents/`)                                         | Primary artifacts to draft                                                                                           |
|-----------------------------------------------------------------------------|----------------------------------------------------------------------------------------------------------------------|
| `agile-user-story-writer.md`                                                | User stories in `docs/user-stories/`                                                                                 |
| `enterprise-architect.md`, `solutions-architect.md`, `systems-architect.md` | Decision records, architecture notes, SDPs (as appropriate); `systems-architect` also threat models                  |
| `devsecops-engineer.md`                                                     | Threat models, change records, problem records, runbooks, CaC/IaC-related proposals                                            |
| `full-stack-developer.md`, `mobile-developer.md`                            | Implementation **against** approved artifacts; may draft supporting stories or ADR input—not unilateral architecture |
| `qa-automation-engineer.md`                                                 | Test plans (in the user story), quality criteria, automation proposals traceable to stories/specs                                        |
| `orchestrator.md`                                                           | Task decomposition plans, subagent dispatch specs (`.agents/commands/cmd-dispatch-subagent.md`), integrated MRs/PRs  |
| `independent-reviewer.md`                                                   | Review findings only (`.agents/protocols/pre-mr-gate.md` → Independent review); no artifacts                         |

If a persona file is empty, still follow this table and `.agents/AGENTS.md` until the persona is filled in.

## Changes to the framework itself

This applies only in the repository that **publishes** the framework (see `CONTRIBUTING.md`). There, `docs/` holds
templates for adopters, so a framework decision record or story would be copied into every adopting repository.

**Which repository is this?** It is the publishing repository only if **both** hold; otherwise, or if unsure, it is an
adopting repository and the normal decision records and stories apply:

1. A git remote (`git remote -v`) is `github.com/dradoaica/cogov-a-sdlc`, or a fork used to contribute to it.
2. The task changes the framework itself, not a product built with it.

A copied `README.md` or `CONTRIBUTING.md` is not evidence: adopters have the same files.

- An **issue** replaces the decision record (Tier 1) or story (Tier 2). It states the problem, the proposed change, the
  options considered, and the existing statements it affects.
- The human maintainer accepts it **before** implementation, in the issue or explicitly in the session. The MR/PR
  description links the issue or records the in-session approval, and `Sources` cites it.
- Every other gate still applies, including the tier statement, the pre-MR gate, and no self-approval.

An adopting repository that changes its own copy of the framework uses the normal decision records and stories.
