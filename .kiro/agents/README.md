# Kiro custom agents

Thin wrappers around the personas in `.agents/agents/`, which stay the only copy. Each wrapper loads its persona, the
steering files, and the skills through `resources`, and sets tools and permissions.

- **Start one** with `kiro-cli chat --v3 --agent <name>`. The V2 engine, the default for `--no-interactive`, does not
  find Markdown agents (tested with kiro-cli 3.14.0 on 2026-12-31).
- **The contract** is inherited from the root `AGENTS.md`, so wrappers do not list it. If you set
  `chat.disableInheritingDefaultResources`, add `file://.agents/AGENTS.md` to each one.
- **Models:** standard-class personas pin `claude-sonnet-4.5`. Most-capable personas pin none, because an agent whose
  model is not in your plan does not start. List yours with `kiro-cli chat --list-models` and choose with `--model` or
  `/model`. A human must accept a lower class (`.agents/protocols/orchestrator-duties.md` → Model assignment).
- **MCP:** set `includeMcpJson: true` in a wrapper that needs it. `.agents/tools/allowed-tools.md` applies to MCP tools
  too.

| Persona | Tools | Shell |
|---|---|---|
| `orchestrator` | read, write, shell, web, subagent | Local git allowed; asks before losing work or rewriting history; push denied |
| `full-stack-developer`, `mobile-developer`, `qa-automation-engineer` | read, write, shell, web | Checker, unit tests, and read-only git allowed; git writes (Rule 01), network, and deletion denied |
| `independent-reviewer` | read | None |
| All others | read, write, web | None |

Add your project's own test and lint commands to the allow lists one by one. Never allow `python3 *`: it would run any
denied command.
