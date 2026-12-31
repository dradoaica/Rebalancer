# Kiro hooks

`govern-check.json` runs `scripts/govern_check.py` after a write or delete in `docs/`, and shows the agent any findings.
It is silent when clean. CI runs the same checker and is the gate; the hook only gives faster feedback. It was tested
with kiro-cli 3.14.0 (V3 engine) on 2026-12-31.

Name new hooks `<what>-on-<when>.json` and follow the [schema](https://kiro.dev/docs/hooks/). A hook that does more than
read-only diagnostics needs human approval (`.agents/tools/allowed-tools.md`).
