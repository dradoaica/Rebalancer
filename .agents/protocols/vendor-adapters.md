# Vendor adapters

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

Vendor adapter files must defer to `.agents/AGENTS.md`. They may add platform-specific mechanics (e.g., tool bindings,
model selection), never contradictory governance.

| Vendor file                            | Tool                                                                            | How `.agents/AGENTS.md` gets loaded                                              |
|----------------------------------------|---------------------------------------------------------------------------------|----------------------------------------------------------------------------------|
| `AGENTS.md` (repository root)          | Codex, OpenCode, Grok Build, Windsurf, Cline, JetBrains Junie, Zed, and similar | Agent reads it (explicit first step)                                             |
| `GEMINI.md` (repository root)          | Gemini CLI; Antigravity (its successor for individual users)                    | Gemini CLI: automatic (`@.agents/AGENTS.md` import). Antigravity: agent reads it |
| `.github/copilot-instructions.md`      | GitHub Copilot (VS Code and others)                                             | Agent reads it (explicit first step)                                             |
| `.claude/CLAUDE.md`                    | Claude Code                                                                     | Automatic (`@../.agents/AGENTS.md` import)                                       |
| `.cursor/rules/co-governed-a-sdlc.mdc` | Cursor (`alwaysApply` rule)                                                     | Agent reads it (explicit first step)                                             |
| `.kiro/steering/co-governed-a-sdlc.md` | Kiro (IDE and CLI; successor to Amazon Q Developer)                             | Automatic (`#[[file:.agents/AGENTS.md]]` include)                                |

Aider loads no instruction file by default: start it with `aider --read .agents/AGENTS.md`, or set `read:` in
`.aider.conf.yml`.

## Adapter requirements

- **Prefer the root `AGENTS.md`.** Add a vendor file only when the tool does not reliably read `AGENTS.md`, or when its
  own file does more (e.g., imports the contract or always applies). Remove an adapter when its tool is retired.
- **Import** `.agents/AGENTS.md` where the tool supports it (e.g., `@path` in Claude Code and Gemini CLI, relative to
  the importing file; `#[[file:path]]` in Kiro steering, relative to the workspace root).
- **Otherwise**, make reading `.agents/AGENTS.md` the explicit first step of every task.
- **Never copy** its content into an adapter; copies drift.
- Add every new adapter to the table above.
- **Personas:** `.agents/agents/` stays the only copy. Claude Code loads it through the relative symlink
  `.claude/agents` → `../.agents/agents`; settings live in each persona's front matter (`.agents/agents/README.md` →
  Front matter). Do not set `isolation: worktree` there: it starts from the default branch, while the dispatch spec
  names the worktree and base. Do not symlink it for a tool with another format or other model values (e.g., Codex uses
  TOML, OpenCode `provider/model`). There, and where symlinks are unavailable (e.g., Windows without `core.symlinks`),
  the agent reads the persona file named in the dispatch spec, and the model is set from `model-class`.
- **Skills:** `.agents/skills/` stays the only copy. If the tool does not scan `.agents/skills/`, expose it with a
  relative symlink from the tool's project skills directory (e.g., `.claude/skills` → `../.agents/skills`), never a
  copy. Record the tool in `.agents/skills/README.md` → Skill discovery.

**Rule:** If a vendor file contradicts `.agents/AGENTS.md`, `.agents/AGENTS.md` wins. Surface the contradiction to the
human.
