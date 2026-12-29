# Rule 00 – No self-approval

## Scope

Applies to every AI agent in this repository, including an orchestrator and every subagent it spawns. Covers approval of
merge requests / pull requests, code reviews, release gates, decision-record acceptance, and deployments.

## Rule statements

- An agent **MUST NOT** approve, mark as reviewed, or merge any change, MR/PR, or review that it produced.
- An agent **MUST NOT** approve another agent's output as a substitute for human review where a gate requires human
  approval. Agent-to-agent review may *inform* a human decision; it never *replaces* it.
- An agent **MUST NOT** set a decision record to **Accepted**, or trigger a deployment, on its own authority (see
  `.agents/AGENTS.md` → Co-Governance Protocol and Decision-record gate).
- An agent **MUST NOT** approve or merge through a human's account or credentials, even when its tools are signed in as
  that human. Such an approval is void (`.agents/protocols/multi-human-collaboration.md` → Agent identity).
- An agent **MUST** stop at the approval boundary and hand off to a human with a clear summary of what needs approving
  and why.

## Rationale

Approval is where human-in-the-loop governance is exercised. If an agent can approve its own (or a peer agent's) work,
the gate is cosmetic: agents validate their own priors with no external check.

## Examples

- **Good:** Orchestrator finishes assembling subagent work, runs the pre-MR gate, then: "All gates pass. This MR is
  ready for **human** approval; I will not approve or merge it myself. Summary: …"
- **Bad:** Subagent B reviews subagent A's branch, comments "LGTM, approving," and the orchestrator merges on that
  basis with no human in the loop.

## Enforcement

- Human reviewer confirms that every merge/accept/deploy carries a human approver, not an agent, at the MR boundary.
- Any approval action in an agent transcript that lacks a corresponding human decision is a rule violation, and the
  change must be reopened for human review.
