# Multi-Agent Orchestration Protocol

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

When a task requires more than one agent persona, or when an orchestrating agent spawns subagents, follow this protocol
to prevent context pollution, contradictory outputs, and compounding errors. If you **coordinate** other agents or
choose their models, also read `.agents/protocols/orchestrator-duties.md`.

## Decomposition rules

1. **One cohesive deliverable per agent turn.** Each agent produces one bounded result; it may span multiple related
   files when needed (for example, an implementation slice and its tests). Do not combine unrelated deliverables in one
   turn.
2. **Declare the active persona** at the start of every turn: `[Persona: enterprise-architect]`.
3. **Declare dependencies.** Before starting, list which artifacts from previous turns this turn depends on. If a
   dependency is missing or unapproved, **draft** it or request a handoff—do not proceed on silent assumptions.
4. **Structured handoff schema.** At the end of each turn, produce a structured handoff block using the format below:

```markdown
### Agent Turn Handoff

- **Persona:** `[active persona identifier, e.g., enterprise-architect]`
- **Model:** `[model, class, and effort, e.g., claude-sonnet (standard), medium]`
- **Artifacts Produced:** `[path or paths to the files in the cohesive deliverable]` (Status: `Draft` / `Proposed`; for
  code, `Ready for validation`)
- **Dependencies Evaluated:** `[governing artifacts consulted, e.g., docs/user-stories/US-0102-export-orders-csv.md]`
- **Key Decisions & Findings:** `[concise summary of decisions made or findings uncovered]`
- **Next Required Persona / Action:** `[target persona and concrete action required next]`
```

## Execution isolation (concurrent agents)

When agents run concurrently, each works in its own git worktree on its own branch. Subagents leave their changes
**uncommitted**, list every changed file in the handoff, and stop; the orchestrator reviews and commits them on each
subagent's branch, integrates the branches after resolving contradictions, runs the pre-MR gate
(`.agents/protocols/pre-mr-gate.md`), and opens the MR. The binding statements are in
`.agents/rules/01-execution-isolation.md` and `.agents/rules/00-no-self-approval.md`.

## Subagent responsibilities

- Accept only the context explicitly handed to them. Do not read the entire conversation history unless instructed.
- Produce only what their persona and the current task require.
- Flag scope creep: if a task requires knowledge outside the current persona's domain, stop and request a handoff.
