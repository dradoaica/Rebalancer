# Runbooks

Runbooks live in this folder: `docs/runbooks/`. Each describes one operational procedure that a human can follow without
AI assistance, possibly at night and under pressure (`.agents/protocols/maintainability.md` → Human-maintainable
infrastructure).

Use the template:

- `runbook-template.md`

## Naming

- `kebab-case-procedure.md` (e.g., `restore-orders-database.md`). One procedure per file. No number and no front matter.

## Rules

- A runbook describes a procedure; it does not approve running it. Production changes still need their change record.
- Never include secrets. Say where they are kept.
- Update it in the same MR/PR as the change that makes it wrong, and set **Last tested** only after someone ran it.
- Agents (typically persona `devsecops-engineer`) **draft** runbooks and mark untested steps "unverified". Humans review
  them in the MR/PR. `scripts/govern_check.py` does not check them.
