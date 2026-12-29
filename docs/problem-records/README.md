# Problem records

Problem records live in this folder: `docs/problem-records/`.

Use the template:

- `problem-record-template.md`

## Naming

- `PRB-NNNN-kebab-case-title.md` (e.g., `PRB-0001-nightly-import-timeouts.md`); front matter `id`: `PRB-NNNN`.
- `NNNN` is the next free number on the **shared trunk**, never reused (see
  `.agents/protocols/artifact-coordination.md`).

### Renumbering of 2026-10-19

On 2026-10-19 the maintainer renumbered the existing records chronologically, an explicit exception to "never
reused". Commit messages and other text written before that date use the old identifiers:

| Old identifier (before 2026-10-19)                      | Current identifier |
|---------------------------------------------------------|--------------------|
| `PRB-2026-10-18-demoted-coordinator-keeps-resources`    | `PRB-0001`         |
| `PRB-2026-10-18-zookeeper-tests-ignored-their-provider` | `PRB-0002`         |
| `PRB-0001`                                              | `PRB-0003`         |

## Metadata

Copy the front matter from `problem-record-template.md` and keep every key.

- `depends-on` is the canonical dependency list (identifiers, not paths); `Sources` adds paths for readers and
  cites nothing missing from it.
- Only a human sets `approved-by`.
- Binding statuses take effect only once merged to the shared trunk.
- Say under the root cause whether the other backends have the same defect (`Other backends` in the template): PRB-0012
  and PRB-0019 were the same mistake, fixed for one kind of backend at a time.

## Statuses (meaning)

- **Open**: a problem recognized; scope and impact defined.
- **Investigating**: evidence collection and hypotheses in progress.
- **Root cause identified**: root cause documented; corrective actions are defined.
- **Closed**: corrective and preventive actions completed (or explicitly accepted/declined).

## Review expectations (human vs. agent)

- Agents **draft** problem records when issues are systemic, recurring, or risk-bearing.
- Humans **review** to ensure the record reflects reality and commitments (owners/actions) are appropriate.

## Must-haves per problem record

- Symptoms and impact
- Evidence (links/queries/tickets) and timeline
- Root cause (or explicitly unknown) + contributing factors
- Corrective actions and preventive measures (tests, monitoring, runbooks)
- Links to related change records and decision records

