---
user-invocable: false
disable-model-invocation: true
---

# Commands (project task shortcuts)

Commands are **repeatable, strictly scoped task specs** that an agent can execute without guessing.

## Must-haves

- Every command file must include:
    - **Purpose**
    - **Inputs required** (explicit list)
    - **Preconditions / gates** (what must already exist/approved)
    - **Steps** (ordered, no optional ambiguity)
    - **Outputs** (exact files/artifacts produced)
    - **Acceptance criteria** (how a human verifies success)
    - **Safety constraints** (what the agent must not do)
    - **Sources** (ADR/spec/change record references)

## Naming and structure

- **This page is not a command**: some tools turn every file in this folder into one. The front matter above hides this
  page there.
- **File naming**: `cmd-<verb>-<object>.md` (e.g., `cmd-draft-adr.md`)
- **One command = one outcome**: keep each command single-purpose.
- **No hidden work**: if a command needs other artifacts (ADR, change record), it must declare them as preconditions.

## Approved commands

- **`cmd-dispatch-subagent`** (`.agents/commands/cmd-dispatch-subagent.md`): hand one deliverable to one subagent with
  persona, model class, acceptance criteria, dependencies, worktree, and constraints.
- **`cmd-map-existing-code`** (`.agents/commands/cmd-map-existing-code.md`): record what an existing codebase actually
  is, with evidence and the commit it describes, before specs and decisions build on it.

## Template

Create new command files by copying this:

```markdown
# <Command name>

## Purpose

## Inputs required

## Preconditions / gates

## Steps (mandatory)

## Outputs

## Acceptance criteria

## Safety constraints

## Sources
```
