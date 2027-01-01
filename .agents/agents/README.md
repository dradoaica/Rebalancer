# Agent personas

This folder holds **specialized agent persona definitions** (one file per role). Before starting a task, identify which
persona applies and adopt its constraints.

## How to use

- Read the persona file **in full** before acting under that role.
- **Do not blend personas** in a single response. If work spans roles, split into discrete steps and declare the active
  persona at the start of each step, for example: `[Persona: solutions-architect]`.
- Each persona file is a short **role charter**; **Artifact ownership** in
  `.agents/protocols/governance-artifacts.md` is authoritative for who drafts what.

## Front matter (subagent settings)

The front matter holds only settings, never governance. A tool that does not load it uses `model-class` and ignores the
rest.

- `name` (the file name without `.md`) and `description` are required.
- `model-class` is the vendor-neutral minimum. Map it to your vendor's model with
  `.agents/protocols/orchestrator-duties.md` → Model assignment, and use a higher class when the tier needs it.
- `model`, `effort`, and `tools`/`disallowedTools` are for Claude Code, which loads these files through the symlink
  `.claude/agents`. Do not add other vendors' model names. A tool that reads these files but does not know the model
  name may use the session's model instead, so check it against `model-class` at dispatch.
- The independent reviewer is read-only, and only the orchestrator starts subagents.
- `orchestrator.md` has no front matter on purpose: the main session is the orchestrator, not a subagent.

Kiro uses wrappers (`.kiro/agents/README.md`). Cursor overrides one persona (`.agents/protocols/vendor-adapters.md` →
Cursor and Grok Build).

## Canonical reference

Gates and traceability live in `.agents/AGENTS.md`; multi-agent orchestration rules live in
`.agents/protocols/multi-agent-orchestration.md`.
