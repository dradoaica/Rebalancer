# Governance checker

`govern_check.py` checks the governance rules a machine can verify. Usage (Python 3.13+, read-only, no dependencies):

- `python3 -I scripts/govern_check.py [--base <shared trunk>]`: exit code 0 is clean, 1 is findings, 2 is a usage or
  parse error.
- `python3 -I -m unittest discover -s scripts/tests`: the checker's own tests.

When to run it, and what to do with the result, is in `.agents/rules/02-governance-checks.md`. This page explains each
check. Every check mirrors a text rule, and the text wins if they disagree.

## Checks

The schema (keys, list-typed keys, statuses) is read from each folder's templates (files named `<type>-template*.md`);
templates and READMEs are not checked. Tests in `scripts/tests/` fail if the checker's hardcoded statuses or naming
patterns drift from the templates and READMEs. Front matter must use the flat subset the templates use (`key: value`,
empty values, quoted strings, inline `[ ]` lists, `#` comments); anything else is `GOV-00`, never a
guess.

| ID     | Check                                                                                                                                                                                                                                              | Mirrors                                            |
|--------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|----------------------------------------------------|
| GOV-00 | Front matter or a template cannot be parsed, or a file is not UTF-8                                                                                                                                                                                | Each folder README → Metadata                      |
| GOV-01 | Front matter present, with every template key in the template's shape (single value or list)                                                                                                                                                       | Each folder README → Metadata ("keep every key")   |
| GOV-02 | `status` is one of the template's allowed values                                                                                                                                                                                                   | Each folder README → Statuses                      |
| GOV-03 | The file is directly in its artifact folder, and its name follows the folder's naming scheme and matches `id`                                                                                                                                      | Each folder README → Naming                        |
| GOV-04 | No two artifacts share an `id`                                                                                                                                                                                                                     | Reconciliation check 1                             |
| GOV-05 | Every identifier in `depends-on`, `supersedes`, and `superseded-by` exists                                                                                                                                                                         | Reconciliation check 4                             |
| GOV-06 | `Sources` is filled in (exempt: `Rejected`, `Deprecated`, or `Superseded` records, and ADR-0000, which predates it); every repository path it cites exists; it cites no artifact missing from `depends-on`                                         | `.agents/AGENTS.md` → Required traceability format |
| GOV-07 | A binding status, or any status that can only follow it, has a non-empty `approved-by` with no placeholder (e.g., `TBD`), `[bot]` account, or common model name (e.g., `claude-opus`); if `.agents/approvers` exists, every approver is listed in it                                                              | Reconciliation check 8; Approval evidence          |
| GOV-08 | A `Proposed`, `Ready`, or `In progress` artifact does not depend on a `Rejected`/`Deprecated`/`Superseded` one                                                                                                                                     | Reconciliation check 5                             |
| GOV-09 | At most one `Accepted` ADR per `decides` value, and one `Accepted` threat model per `scope` value                                                                                                                                                  | Reconciliation check 3 (exact-match half)          |
| GOV-10 | With `--base`: an approved ADR or change record changed only `status`, `date`, `approved-by`, `superseded-by` (a change record's Post-implementation section may only grow: its earlier lines stay, in order; template placeholders may be filled), and did not go back to an unapproved status | `.agents/AGENTS.md` → Immutable audit trail        |
| GOV-11 | Every skill in `.agents/skills/` has a provenance row that names it exactly, with source, version, license, and date; an unlicensed skill is printed as a note, not a finding                                                                                             | `.agents/rules/10-imported-assets.md`              |
| GOV-12 | A `Ready`, `In progress`, or `Done` story does not depend on a `Proposed` or `Rejected` ADR (GOV-08 reports `Rejected` for the first two)                                                                                                          | `.agents/concepts/agile.md` → Definition of Ready  |
| GOV-13 | With `--base`: a dependency manifest or lock file changed. Printed as a note, not a finding: patch and minor upgrades are allowed, and the checker cannot read the MR/PR                                                                           | `.agents/AGENTS.md` → Tier classification rules    |
| GOV-14 | An approved artifact has no text left that the template marks in braces (e.g., `{Testable criterion}`). ADRs and change records are checked only with `--base`, and only when newly approved, because an approved one cannot be edited | `.agents/protocols/multi-human-collaboration.md` → Binding statuses |

**Not checked (human review):** changes to an approved story, threat model, or SDP; tier correctness, duplicate
artifacts by meaning (reconciliation check 2), status and ownership conflicts across branches (6, 7), whether
`approved-by` matches the MR/PR approver (second half of 8), whether it names a human and not an agent (GOV-07 catches
only common names), a missing `owner` or `superseded-by`, and content quality. A story that does not list its ADR in
`depends-on` also passes GOV-12: the reviewer checks that the list is complete.

The reconciliation checks are numbered in `.agents/protocols/artifact-coordination.md` → Governance reconciliation.

## Other scripts

- `agent_hook.py`: the hook that every agent tool calls (`.agents/protocols/vendor-adapters.md` → Hooks and
  permissions). It runs the checker and does not re-implement it.
- `install.py` (framework repository only): installs or upgrades the framework in another repository. See the
  framework's README.
