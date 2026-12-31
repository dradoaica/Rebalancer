# Multi-Human Collaboration Protocol

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

How several humans, and their agents, integrate and approve work in one repository from different machines.

**Before you allocate an identifier, draft or change an artifact under `docs/`, or right after you sync from the shared
trunk,** also read `.agents/protocols/artifact-coordination.md`: it covers identifiers, duplicate and contradictory
artifacts, the reconciliation checks, and merge conflicts.

## Integration authority

- **Local:** each machine's orchestrator holds the git monopoly for its own agents
  (`.agents/protocols/multi-agent-orchestration.md`).
- **Shared:** the **shared trunk** (default branch of the shared remote, e.g., `origin/main`) is the source of truth for
  governance artifacts. Humans integrate only through **human-reviewed MRs/PRs** into it. No orchestrator has authority
  over other human branches or artifacts.

## Binding statuses take effect only on the shared trunk

- A binding status (`Accepted` decision record, threat model, or SDP; `Ready` user story; `Approved` change record)
  takes effect only once merged into the shared trunk via a human-approved MR/PR. Elsewhere, it is a proposal.
- A Tier 1 decision record therefore merges in its **own MR/PR before** the implementation that depends on it;
  implementation branches then rebase onto the shared trunk.
- An artifact **MUST NOT** get a binding status while it still contains text its template marks in braces (e.g.,
  `{Testable criterion}`): replace it, or remove the optional section.
- Agents **MUST NOT** treat an artifact as approved because it is approved on a local or feature branch.

## Approval evidence

- Evidence is the approver's handle in front matter `approved-by` **plus** the same person's approval on the MR/PR
  that merges the artifact into the shared trunk.
- Teams **should** enforce this with path-scoped required reviewers where the platform supports it (e.g.,
  `CODEOWNERS` on GitHub/GitLab, required reviewers by path on Azure DevOps); otherwise the reviewer verifies it.
- `approved-by` names a human's handle: never a placeholder (`TBD`), a bot account, or a model.
- Teams **should** list the humans who may approve in `.agents/approvers`: one handle per line, `#` for comments. The
  checker then rejects every other name (GOV-07). Keep people who left, because their past approvals stay valid. Agents
  **MUST NOT** add a name on their own initiative.
- Agents never fill in `approved-by` on their own initiative; they may only record a human's explicit, in-session
  approval, naming that human. They report binding statuses that lack it.

### Agent identity

An approval is evidence only if it cannot have come from the agent.

- The account that opens an agent-produced MR/PR **MUST NOT** belong to the human who will approve it, except under the
  solo-maintainer fallback below. Give agents their own account (a machine user or app) that can push branches and open
  MRs/PRs but cannot approve, merge, or bypass branch protection.
- Until that account exists, an agent signed in as the approver prepares the branch and the MR/PR description, then
  tells the human which rule stops it from opening the MR/PR.

**Solo maintainer.** When one human is the only possible approver:

- **Preferred:** use the agent account above. The maintainer then approves and merges as usual; this also works on
  platforms that do not let authors approve their own MR/PR (e.g., GitHub).
- **Fallback, without an agent account:** the agent may open the MR/PR from the maintainer's account once the maintainer
  approves that action. The description **MUST** say `Approval: solo maintainer, no separate agent account`. The
  maintainer reviews the diff, sets `approved-by`, and merges **personally**; that merge replaces the MR/PR approval as
  evidence. This is weaker, because the platform cannot show who acted, so it ends when a second approver joins.

## Claim work early

Claim a story **when work starts**, not when it ends: assign it in the issue tracker, or open a draft MR/PR that sets
its `owner` and `In progress` status. Before starting, check both (and the shared trunk); if the story is already
claimed by another owner, stop and tell the human.
