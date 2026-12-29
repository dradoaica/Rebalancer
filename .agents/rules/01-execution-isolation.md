# Rule 01 - Multi-agent execution isolation

## Scope

Applies whenever more than one agent works concurrently on the same repository (an orchestrator plus one or more
subagents). Covers where each agent does its work and who may write to git.

## Rule statements

- Each agent **MUST** work in its **own git worktree on its own branch**. Agents **MUST NOT** share a working tree, so
  one agent's uncommitted changes can never disrupt another's.
- Only the **orchestrator MUST** commit and merge locally ("git monopoly"). Subagents leave their changes uncommitted in
  their own worktree and list every changed file in the handoff; they **MUST NOT** commit or merge. The orchestrator
  commits those changes on the subagent's branch.
- A subagent's worktree **MUST NOT** be removed until its changes are committed or a human confirms discarding them.
- The orchestrator **MUST** integrate subagent branches only after resolving contradictions between their outputs (see
  `.agents/protocols/orchestrator-duties.md` → Orchestrator responsibilities) and **MUST NOT** silently merge
  conflicting outputs.
- Merging or pushing to any **shared** branch, and opening an MR, remain subject to the human-approval gates in
  `.agents/AGENTS.md` and to all applicable pre-MR checks (full test suite, regression, static analysis, and
  baseline-drift abort where relevant). Checks marked `N/A` require a rationale and human acceptance.
- No agent may approve the resulting MR or deploy — see `.agents/rules/00-no-self-approval.md`.

## Rationale

Concurrent agents sharing one working tree overwrite each other and produce non-reproducible merges. Per-agent
worktrees isolate them; a single committer gives one auditable place to detect and resolve conflicts.

## Examples

- **Good:** Orchestrator creates `agent/story-123-api` and `agent/story-123-tests` worktrees, dispatches one subagent to
  each, collects both branches, resolves overlap, runs the pre-MR gate, and opens one MR for human approval.
- **Bad:** Two subagents edit files in the same checkout; the second agent's commit clobbers the first's uncommitted
  work, and each subagent pushes its own branch straight to the shared remote.

## Enforcement

- Human reviewer confirms the MR came from an orchestrator-integrated branch, not from subagents writing to a shared
  tree or merging independently.
- Branch/worktree naming makes per-agent isolation visible in `git worktree list` and branch history.
