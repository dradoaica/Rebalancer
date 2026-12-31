## Change classification

- **Tier:** `1 / 2 / 3 / 4` – {one-line rationale}
- **Issue / governing artifacts:** {link issue (framework repos) or list IDs from `depends-on`}
- **AI assistance:** {none / tool and model used; note whether solo-maintainer fallback applies}

## Sources

- {`path` (ID, section) — must match `depends-on` for governance artifacts}

## Pre-MR gate (`.agents/protocols/pre-mr-gate.md`)

Mark a check that does not apply `N/A` with a rationale.

- [ ] Full test suite and regression tests green; affected existing behaviors stated
- [ ] Static analysis and secrets scan clean; no negative baseline drift
- [ ] Tier matches the diff; every `GOV-13` note answered below
- [ ] `python3 -I scripts/govern_check.py --base <shared-trunk>` run; output pasted below
- [ ] Imported assets have provenance entries (`.agents/rules/10-imported-assets.md`)

### `govern_check.py` output

```text
{paste stdout/stderr including the "Not checked (human review)" line}
```

### `GOV-13` dependency notes (if any)

- {Cite the `Accepted` decision record, or explain why the change is not Tier 1, or "None"}

### Independent review (Tier 1–2)

- **Reviewer:** `{model, class, and effort; "same model as the author" if so}`, `{subagent / new session}`
- **Given:** `{paths and identifiers}`
- **Re-checks:** `{0–2}`
- **Fixed:** `{findings fixed, or None}`
- **Open:** `{each finding, why it matters, and author position, or None}`
- **Not checked:** `{areas or checks not covered}`

---

*Agent note: do not approve, merge, or treat a clean check or review as approval (`.agents/rules/00-no-self-approval.md`).*
