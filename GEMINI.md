# Gemini CLI and Antigravity instructions (adapter)

Canonical repository agent standard. Gemini CLI imports it below. Antigravity (`agy`) does not expand the import; it
loads the same text from the root `AGENTS.md`. If the text is missing from context, read `.agents/AGENTS.md` in full
before any task.

@.agents/AGENTS.md

## Antigravity (`agy`) mechanics

- **Rules:** `agy` does not load `.agents/rules/*.md`. Read the matching ones before acting.
- **Isolation:** start concurrent writers in an isolated workspace (`branch` or `share`, never `inherit`) or their own
  git worktree (Rule 01). Subagents leave changes uncommitted.
- **Independent reviewer:** start a subagent without write tools, and select a different model of the required class
  instead of `inherit`.
- **Checks:** run `python3 -I scripts/govern_check.py` before handoff. The hook in `.agents/hooks.json` is only
  feedback.

If these instructions conflict with `.agents/AGENTS.md`, `.agents/AGENTS.md` wins.
