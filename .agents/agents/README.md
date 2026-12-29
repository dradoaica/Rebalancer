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

Claude Code loads these files as subagents through the symlink `.claude/agents` → `.agents/agents`. The front matter
holds only settings, never governance; a tool that does not load it uses `model-class` and ignores the rest:

- `name` (the file name without `.md`) and `description` are required.
- `model-class` is the vendor-neutral default and applies to every tool. Map it to your vendor's model with
  `.agents/protocols/orchestrator-duties.md` → Model assignment, and use a higher class when the tier needs it.
- `model` and `effort` are the Claude Code form of that default, because its `model` field takes one value. Do not add
  other vendors' model names here. Other tools that read `.claude/agents` may not know `opus` or `sonnet`: there, set
  the model at dispatch from `model-class`.
- `tools` or `disallowedTools` limit what the persona can do: the independent reviewer is read-only, and no persona
  starts its own subagents.
- `orchestrator.md` has no front matter on purpose: the main session is the orchestrator, not a subagent.

## Canonical reference

Gates and traceability live in `.agents/AGENTS.md`; multi-agent orchestration rules live in
`.agents/protocols/multi-agent-orchestration.md`.
