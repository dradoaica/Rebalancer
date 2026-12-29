# Rule 02 – Executable governance checks

## Scope

Applies to every AI agent in this repository, and to every human reviewer, for the governance rules a machine can
verify. Covers `scripts/govern_check.py`, its tests in `scripts/tests/`, and anything that runs it (agents, harness
hooks, CI).

## Rule statements

- An agent **MUST** run `python3 -I scripts/govern_check.py` before opening an MR/PR (with `--base <shared trunk>` when
  the diff touches `docs/` or a dependency file) and after every sync from the shared trunk, and **MUST** report its
  output.
- Any finding (explained by its `GOV` number in `scripts/README.md`), and any exit code `2` (usage or parse error),
  **MUST** block the MR/PR until it is fixed or a human accepts it as `N/A` with a rationale.
- An agent **MUST** answer every `GOV-13` note in the MR/PR description: cite the `Accepted` decision record, or say
  why the change is not Tier 1.
- An agent **MUST NOT** change the checker, its tests, or a template in the same change that produced the finding
  it silences. A change to the checker goes in a separate, reviewed change.
- An agent **MUST NOT** present a clean result as approval, or as covering anything outside the checks listed in
  `scripts/README.md`; it reports the checker's "Not checked" line with the result.
- Every check **MUST** mirror a text rule in `.agents/` or `docs/*/README.md`. The text stays canonical: if the
  checker and a text rule disagree, the checker is the defect. Hooks and CI **MUST** call this script, not
  re-implement its checks.
- The checker **MUST** stay read-only and dependency-free: Python 3.13+ standard library only, no file writes, no
  network, and no subprocess other than read-only `git` (only with `--base`).
- If Python 3.13+ is unavailable, the agent **MUST** perform the checks in `scripts/README.md` by hand and record the
  checker as `N/A` with a rationale for human acceptance.

## Rationale

Every other gate is text that agents read and a human verifies. With several agents and models that does not scale:
agents cite artifacts that do not exist, and mechanical checks pile up on the reviewer until approval becomes cosmetic.
A check that runs the same way for every model leaves reviewers free to spend their time on judgment.

It is a standard-library Python script because shell makes cross-file checks fragile, third-party linters add a
dependency for every adopter, and vendor-specific hooks cover one tool only. It is a rule rather than a decision record
because a framework record in `docs/` would be copied into every adopting repository and collide with its numbering.

## Examples

- **Good:** Before opening an MR that adds `docs/user-stories/US-0004-export.md`, the agent runs the checker with
  `--base origin/main`, gets `GOV-06 Sources cites ADR-0003, which is missing from depends-on`, adds `ADR-0003` to
  `depends-on`, reruns until clean, and puts the output and its "Not checked" line in the MR description.
- **Bad:** The checker reports `GOV-07` on an `Accepted` ADR with an empty `approved-by`; in the same branch the agent
  removes `Accepted` from the statuses the checker treats as binding, and reports "governance check green".

## Enforcement

- The human reviewer confirms the MR/PR shows the checker output, and that every finding was fixed or accepted as
  `N/A` by a human.
- Changes to `scripts/govern_check.py` or `scripts/tests/` arrive in their own MR/PR, with
  `python3 -I -m unittest discover -s scripts/tests` passing.
- On GitHub, `.github/workflows/govern-check.yml` runs the tests and the checker. It blocks a merge only if branch
  protection makes it a required check. Its actions are pinned by commit; adding or updating one is a dependency change
  with its own review. On other platforms, call the same script.
