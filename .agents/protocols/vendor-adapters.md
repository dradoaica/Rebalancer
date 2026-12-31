# Vendor adapters

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

Vendor adapter files must defer to `.agents/AGENTS.md`. They may add platform-specific mechanics (e.g., tool bindings,
model selection), never contradictory governance.

| Vendor file | Tool | How the contract gets loaded |
|---|---|---|
| [`AGENTS.md`](../../AGENTS.md) (root; symlink to `.agents/AGENTS.md`) | Codex, OpenCode, Grok Build, Cursor, Antigravity, Kiro, Windsurf, Cline, JetBrains Junie, Zed, and similar | Automatic where the tool reads a root `AGENTS.md` |
| [`GEMINI.md`](../../GEMINI.md) | Gemini CLI | Automatic (`@.agents/AGENTS.md` import). Antigravity reads this file too, but does not expand the import |
| [`.github/copilot-instructions.md`](../../.github/copilot-instructions.md) | Copilot clients/features that support repository-wide instructions | Points to the contract; Copilot CLI also loads the root `AGENTS.md` |
| [`.claude/CLAUDE.md`](../../.claude/CLAUDE.md), [`.claude/settings.json`](../../.claude/settings.json) | Claude Code | Automatic (`@../.agents/AGENTS.md` import); it skips `AGENTS.md` when a `CLAUDE.md` exists |
| [`.cursor/rules/co-governed-a-sdlc.mdc`](../../.cursor/rules/co-governed-a-sdlc.mdc) and other `.cursor/` files | Cursor / Grok Build desktop app, IDE, and cloud agents | Root `AGENTS.md`; the rule adds mechanics (see **Cursor and Grok Build**) |
| [`.grok/config.toml`](../../.grok/config.toml), [`.grok/hooks/governance.json`](../../.grok/hooks/governance.json) | Grok Build terminal app (`grok`) | Root `AGENTS.md` |
| [`.kiro/steering/co-governed-a-sdlc.md`](../../.kiro/steering/co-governed-a-sdlc.md) | Kiro main session (IDE and CLI) | Root `AGENTS.md`; the steering file does not include it, or it would load twice |
| `.kiro/agents/<persona>.md` | Kiro custom agents (IDE and CLI) | Via `resources:` in each wrapper (see **Kiro custom agents** below) |

**The root `AGENTS.md` is a symlink**, so there is one contract and no copy. Checked on 2026-12-31 by asking each tool,
in a test repository, to quote a code word that only the contract contained: Antigravity and Kiro CLI had it once, and
Copilot CLI twice. Not tested: Codex, OpenCode, Cursor, Grok Build, Windsurf, Cline, Junie, Zed. Where Git cannot create
symlinks (Windows without `core.symlinks`), the file holds the text `.agents/AGENTS.md`: tell the agent to read that
path.

Aider loads no instruction file by default: start it with `aider --read .agents/AGENTS.md`, or set `read:` in
`.aider.conf.yml`.

## Hooks and permissions

Every tool's hook calls `scripts/agent_hook.py`:

| Tool | `guard`: blocks approving or merging an MR/PR | `check`: returns checker findings to the agent | Asks before push, history rewrite, MR/PR |
|---|---|---|---|
| Claude Code | `.claude/settings.json` | At the end of a turn | `.claude/settings.json` |
| Cursor / Grok Build desktop app | `.cursor/hooks.json` | At the end of a turn | The `guard` hook |
| Grok Build terminal app | `.grok/hooks/governance.json`, after `/hooks-trust` | No: run the checker yourself | `.grok/config.toml` |
| Kiro | No | After a write in `docs/` | `permissions` in each persona wrapper |
| Antigravity | No | After a write in `docs/` | No |

They match command text and fail open. They catch honest mistakes; they are **not a security boundary** and do not
replace branch protection.

## Kiro custom agents

`.kiro/agents/<persona>.md` wraps each persona and never copies it. Mechanics, models, and permissions are in
`.kiro/agents/README.md`.

## Cursor and Grok Build

Cursor is now part of Grok Build ([cursor.com/changelog](https://cursor.com/changelog)). The desktop app, IDE, and cloud
agents read `.cursor/`. The terminal app (`grok`) reads `.grok/`, and also `.cursor/rules/`, `.cursor/hooks.json`, and
`.claude/settings.json`. This section follows the vendor documentation (checked 2026-12-31) and was **not run locally**:

- `.cursor/agents/independent-reviewer.md` exists because the desktop app also loads `.claude/agents/`, but documents
  `readonly`, not `tools` ([subagents](https://docs.grok.com/build/agents-window/subagents)). For the other personas,
  set the model at dispatch: their `model` values are Claude Code names.
- `.cursor/BUGBOT.md` links the rules, because Bugbot does not read `.cursor/rules/`
  ([Bugbot](https://docs.grok.com/build/agents-window/bugbot)).
- `.grok/skills` is a symlink, because the terminal app does not list `.agents/skills` as a project location.
- Hooks and permissions: [desktop](https://docs.grok.com/build/agents-window/hooks.md),
  [terminal](https://docs.grok.com/build/features/hooks), [settings](https://docs.grok.com/build/settings/reference).

## Antigravity (`agy`)

Antigravity auto-loads the root `AGENTS.md` and `GEMINI.md` and discovers `.agents/skills/`, but not
`.agents/rules/*.md`. It does not expand the import in `GEMINI.md`, so it loads the contract once (tested 2026-12-31).

## Adapter requirements

- **Prefer the root `AGENTS.md`.** Add a vendor file only when the tool does not reliably read `AGENTS.md`, or when its
  own file does more (e.g., imports the contract or always applies). Remove an adapter when its tool is retired.
- **Scope support claims to a client and feature.** Vendor behavior may differ across products, clients, and tasks.
  Cite maintained vendor documentation and the date checked; distinguish documented support from locally verified
  behavior, and mark unverified claims explicitly. Recheck these claims when updating an adapter.
- **Load it once.** If the tool reads the root `AGENTS.md`, its own adapter must not import the contract again.
  Otherwise **import** `.agents/AGENTS.md` where the tool supports it (e.g., `@path` in Claude Code and Gemini CLI,
  relative to the importing file).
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

For GitHub Copilot, repository-wide and agent-instruction support varies by client and feature. Check
[GitHub's current support matrix](https://docs.github.com/en/copilot/reference/custom-instructions-support) rather
than treating “Copilot” as one loading environment. This reference was checked on 2026-12-31.

**Rule:** If a vendor file contradicts `.agents/AGENTS.md`, `.agents/AGENTS.md` wins. Surface the contradiction to the
human.
