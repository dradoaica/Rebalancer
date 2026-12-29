# Agent instructions (adapter)

Shared entry point for every tool that reads `AGENTS.md` at the repository root (for example, **OpenAI Codex**,
**OpenCode**, **Grok Build**, **Windsurf**, **Cline**, **JetBrains Junie**, and **Zed**). It is a pointer only.

Before any task, read the canonical repository agent standard, `.agents/AGENTS.md`, in full (this tool does not load
it automatically), then the `.agents/protocols/` files whose triggers apply.

If these instructions conflict with the repository standard, the repository standard wins.
