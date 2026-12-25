# Multi-Agent Orchestration Protocol

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

When a task requires more than one agent persona, or when an orchestrating agent spawns subagents, follow this protocol
to prevent context pollution, contradictory outputs, and compounding errors.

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
- **Artifacts Produced:** `[path or paths to the files in the cohesive deliverable]` (Status: `Draft` / `Proposed` /
  `Validated`)
- **Dependencies Evaluated:** `[governing artifacts consulted, e.g., docs/user-stories/US-0102-export-orders-csv.md]`
- **Key Decisions & Findings:** `[concise summary of decisions made or findings uncovered]`
- **Next Required Persona / Action:** `[target persona and concrete action required next]`
```

## Orchestrator responsibilities

The orchestrating agent (the agent coordinating other agents, which may be the human's primary chat agent) must:

- Act under the `orchestrator` persona (`.agents/agents/orchestrator.md`).
- Maintain a **task decomposition plan** visible to the human before execution begins.
- Get human approval of the plan before dispatching subagents.
- Dispatch every subagent with `.agents/commands/cmd-dispatch-subagent.md`, and assign its model per **Model
  assignment** below. The read-only independent reviewer is part of the pre-MR gate: it needs no plan approval or
  dispatch spec, only its brief (`.agents/protocols/pre-mr-gate.md` → Independent review).
- Keep the **review-load limit** (`.agents/AGENTS.md` → Co-Governance Protocol) across all its subagents: their drafts
  and MRs count against the same human reviewer.
- Mark a handoff `Validated` only after its acceptance criteria and `scripts/govern_check.py` pass.
- Collect and validate the handoff notes from each subagent before passing context forward.
- Detect and surface contradictions between subagent outputs before presenting a combined result.
- Never silently merge conflicting outputs.
- **Hold the git monopoly.** The orchestrator is the **only** agent that commits and merges locally. Subagents leave
  their changes **uncommitted** in their own worktrees; the orchestrator reviews and commits them on each subagent's
  branch, then integrates the branches after resolving contradictions. See
  `.agents/rules/01-execution-isolation.md`. The monopoly is **per machine**; across humans, integration happens only
  through human-reviewed MRs/PRs (see `.agents/protocols/multi-human-collaboration.md`).

## Model assignment

Assign every agent at least the model class its work needs. The classes are vendor-neutral; the model names below are
examples, and other vendors' equivalents qualify.

| Work                                                                                                                                                                                                         | Minimum model class  | Minimum effort |
|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|----------------------|----------------|
| Orchestration and decomposition; Tier 1 decision records and implementation; threat models; Tier 1 or security-relevant review; reconciliation checks the checker does not cover (2, 6, 7, and 3 by meaning) | Most capable         | High           |
| Tier 2 stories and implementation; test plans; other reviews that inform a human                                                                                                                             | Standard             | Medium         |
| Tier 3–4 changes; running `scripts/govern_check.py` and fixing its findings; search and summaries                                                                                                            | Any, including small | Any            |

Example models per class (checked 2026-12-25; examples, not an allowlist). For a vendor not listed, or once a name is
out of date, use the vendor's equivalent and record it in the handoff:

| Class (`model-class` in persona files) | Anthropic                 | OpenAI    |
|----------------------------------------|---------------------------|-----------|
| Most capable (`most-capable`)          | Claude Opus, Claude Fable | GPT Astra |
| Standard (`standard`)                  | Claude Sonnet             | GPT Sol   |
| Small                                  | Claude Haiku              | GPT Luna  |

- **Most capable** is a class, not one model: any model a vendor positions for complex agentic work qualifies. Where a
  vendor has several (Claude Opus and Claude Fable), either meets the minimum; move to the higher one when the first
  falls short at high effort.
- **Effort** is the tool's reasoning-effort setting. If the tool does not expose it, record `not exposed`.
- **Review with a different model** from the author's when another of the required class is available (e.g., Claude
  Fable for work by Claude Opus): the same model tends to miss its own mistakes. The persona defaults do not ensure
  this, so check it at dispatch. If only the author's model is available, use it and say so in the review report.
- The tier of the work picks the row; if the tier is unclear, use the higher row.
- If the required class or effort is unavailable, do not downgrade silently: tell the human, and proceed only with their
  explicit acceptance, recorded in the handoff.
- Record the model and effort in the dispatch spec and in the Agent Turn Handoff.
- A more capable model never waives a gate: Tier 1 work still needs an `Accepted` decision record.

## Execution isolation (concurrent agents)

When agents run concurrently, isolate their work so one agent can never disrupt another's:

1. **One worktree per agent.** Each agent works in its own git worktree on its own branch. Agents do not share a working
   tree. Everything is merged afterward by the orchestrator.
2. **One committer.** Only the orchestrator commits and merges locally (the git monopoly above). Subagents leave
   uncommitted changes in their worktree, list every changed file in the handoff, and stop; they do not commit or merge.
3. **No self-approval.** No agent approves the MR or deploy that it (or another agent) produced; approval is a
   human-only act. See `.agents/rules/00-no-self-approval.md`.
4. **Gates before an MR.** An agent may open an MR only after all applicable checks in the **pre-MR gate** pass,
   including the full test suite, regression tests, and static analysis (e.g., Sonar/SAST) when relevant. Where quality
   baselines exist (e.g., extraction accuracy), any negative drift against baseline **aborts** the MR. See
   `.agents/protocols/pre-mr-gate.md`.

These rules are extensions in `.agents/rules/` (`00-no-self-approval.md`, `01-execution-isolation.md`);
`.agents/AGENTS.md`
and this protocol remain canonical if they ever conflict.

## Subagent responsibilities

- Accept only the context explicitly handed to them. Do not read the entire conversation history unless instructed.
- Produce only what their persona and the current task require.
- Flag scope creep: if a task requires knowledge outside the current persona's domain, stop and request a handoff.
