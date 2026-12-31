---
inclusion: always
---

# Kiro instructions (adapter)

The canonical repository agent standard is the root `AGENTS.md` (a symlink to `.agents/AGENTS.md`), which Kiro always
loads. Do not include it here as well: it would load twice. If its text is not in your context, read `.agents/AGENTS.md`
in full before any task.

Also read the `.agents/protocols/` files whose triggers apply.

If these instructions conflict with the repository standard, the repository standard wins.

For Kiro custom agent mechanics (`.kiro/agents/`, resource loading, tool access, and the governance-check hook),
see `.agents/protocols/vendor-adapters.md` → Kiro custom agents.
