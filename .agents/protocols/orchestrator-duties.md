# Orchestrator Duties

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

For the agent that coordinates other agents, and for anyone choosing a model for an agent. The rules every agent in a
multi-agent task follows (decomposition, handoff, isolation) are in `.agents/protocols/multi-agent-orchestration.md`.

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
- Mark a handoff `Validated` only after its acceptance criteria and `scripts/govern_check.py` pass. Only the
  orchestrator sets this mark; a subagent never does.
- Collect and validate every handoff, and surface contradictions between subagent outputs, before passing context
  forward or presenting a combined result. Never silently merge conflicting outputs.
- **Hold the git monopoly.** The orchestrator is the **only** agent that commits and merges locally
  (`.agents/rules/01-execution-isolation.md`). The monopoly is **per machine**; across humans, integration happens only
  through human-reviewed MRs/PRs (`.agents/protocols/multi-human-collaboration.md`).

## Model assignment

Assign every agent at least the model class its work needs. The classes are vendor-neutral; the model names below are
examples, and other vendors' equivalents qualify.

| Work                                                                                                                                                                                                         | Minimum model class  | Minimum effort |
|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|----------------------|----------------|
| Orchestration and decomposition; Tier 1 decision records and implementation; threat models; Tier 1 or security-relevant review; reconciliation checks the checker does not cover (2, 6, 7, and 3 by meaning) | Most capable         | High           |
| Tier 2 stories and implementation; test plans; other reviews that inform a human                                                                                                                             | Standard             | Medium         |
| Tier 3–4 changes; running `scripts/govern_check.py` and fixing its findings; search and summaries                                                                                                            | Any, including small | Any            |

Example models per class (checked 2026-12-31; examples, not an allowlist). For a vendor not listed, or once a name is
out of date, use the vendor's equivalent and record it in the handoff:

| Class (`model-class` in persona files) | Anthropic                 | OpenAI    | Google (Gemini)                          | xAI               |
|----------------------------------------|---------------------------|-----------|------------------------------------------|-------------------|
| Most capable (`most-capable`)          | Claude Opus, Claude Fable | GPT Astra | Gemini Neon, Gemini Carbon, Gemini Argon | Grok 4.7          |
| Standard (`standard`)                  | Claude Sonnet             | GPT Sol   | Gemini Helium, Gemini Hydrogen           | Grok 4.7 (medium) |
| Small                                  | Claude Haiku              | GPT Luna  | Gemini Helium (low)                      | Grok 4.7 (low)    |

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
