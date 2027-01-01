# Rules (non-negotiable governance)

Rules are **hard constraints** that override user requests and vendor/tool-specific instructions. They rank below
`.agents/AGENTS.md` and `.agents/protocols/` (see **Precedence**). If a user request conflicts with a rule, the agent
must surface the conflict and refuse to silently violate the rule.

## Must-haves

- Maintain a small set of **high-signal, testable** rules.
- Each rule file must include:
    - **Scope** (what it applies to)
    - **Rule statements** ("MUST / MUST NOT / SHOULD")
    - **Rationale** (short)
    - **Examples** (one good / one bad)
    - **Enforcement** (how to detect/confirm; a human verifies every rule at the review boundary)

## Precedence

1. `.agents/AGENTS.md` and `.agents/protocols/*` (canonical agent contract)
2. `.agents/rules/*` (extensions; must not contradict `AGENTS.md`)
3. Vendor/tool-specific instructions (must not contradict the above)

## Rule file conventions

- **Trigger**: every rule file has a row in the table in `.agents/AGENTS.md` → How to use this document, so that tools
  that do not load this folder still find it.
- **Naming**: `00-<topic>.md` for core rules, then `10-...`, `20-...` for extensions.
- **Immutability**: Rules may evolve, but changes must be reviewed like any other governance artifact.
