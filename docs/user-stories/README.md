# User stories

User stories live in this folder: `docs/user-stories/`.

Use the template:

- `user-story-template.md`

## Naming

- `US-NNNN-kebab-case-title.md` (e.g., `US-0001-export-orders-csv.md`); front matter `id`: `US-NNNN`.
- `NNNN` is the next free number on the **shared trunk**, never reused (see
  `.agents/protocols/artifact-coordination.md`).

### Renumbering of 2026-10-20

On 2026-10-20 the maintainer widened the first fourteen identifiers to the four digits of the naming rule:
`US-001` … `US-014` became `US-0001` … `US-0014`, with the same numbers and titles. Commit messages and other text
written before that date use the three-digit identifiers.

## Metadata

Copy the front matter from `user-story-template.md` and keep every key.

- `depends-on` is the canonical dependency list (identifiers, not paths); `Sources` adds paths for readers and
  cites nothing missing from it.
- Only a human sets `approved-by`.
- Binding statuses take effect only once merged to the shared trunk.

## Statuses (meaning)

- **Draft**: being written/refined; not ready to commit to.
- **Ready**: Definition of Ready met, including every ADR in `depends-on` being `Accepted`; can be
  pulled into an iteration.
- **In progress**: being implemented.
- **Done**: acceptance criteria met; release/change record linked if applicable.
- **Canceled**: intentionally not doing; keep rationale.

## Review expectations (human vs. agent)

- Agents (typically persona `agile-user-story-writer`) **draft** stories using the template.
- Humans **review/approve** story readiness before treating it as committed scope (org-specific gate).

## Must-haves per story

- Clear **As a / I want / So that**
- **Testable** acceptance criteria
- A **test plan** that covers each criterion (there is no separate test-plan document)
- Explicit **non-goals**
- **Security & compliance** notes (or "N/A" with rationale)
- `Sources` links to decision records / SDPs / change records when relevant

