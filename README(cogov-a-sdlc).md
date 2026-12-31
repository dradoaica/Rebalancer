# Co-Governed Agentic SDLC (Software Development Life Cycle)

A spec‑first framework for human and agent co‑governance across SSDLC using the DevSecOps, Agile, TOGAF, and ITIL
frameworks to ensure long‑term maintainability and to reduce AI‑induced delusional spiraling.

## Start here

The **single canonical entrypoint** for AI agents and humans using agents in this repository is:

- `.agents/AGENTS.md`

Each supported tool reaches it through the root `AGENTS.md`, a symlink to it, or through its own adapter file (e.g.,
Claude Code and Gemini CLI). The full list, including Aider setup, is in
`.agents/protocols/vendor-adapters.md`.

Use the `docs/initial-product-specs/README.md` to begin.

## Install and upgrade

From a clone of this repository at the version you want (Python 3.13+, Git):

```shell
python3 -I scripts/install.py ../your-repo           # show what would change
python3 -I scripts/install.py ../your-repo --apply   # write it, then review with git diff and commit
```

It copies only framework files, not this project's changelog, security policy, or code owners. Run it again from a newer
version to upgrade. A file you changed is never overwritten: the new version is written next to it as
`NAME.framework-new` for you to merge.

Then protect your shared trunk: require a pull request and the `govern-check` job, and add a `CODEOWNERS` file for
`.agents/` and `docs/`. Until you do, every gate relies on people and agents following the text.

## Single-repository setups

If your project lives in **one repository**, install the framework **in the same repo** as the codebase. Use
`.agents/AGENTS.md` as the canonical agent entrypoint and store governance artifacts under `docs/` as laid out below.

## Multi-repository setups

If you use the framework across **several repositories**, the recommended approach is to keep **this** repository as the
**parent**, and add the other repos as **Git submodules**. That preserves one canonical `.agents/` contract and
traceability while each codebase keeps its own history and remotes.

Git records submodules in **`.gitmodules`** at the repository root. That file is created or updated when you run
`git submodule add <url> <path>`. Example:

```gitconfig
[submodule "repos/api"]
	path = repos/api
	url = https://github.com/your-org/your-api.git
[submodule "repos/web"]
	path = repos/web
	url = https://github.com/your-org/your-web.git
```

## Repository layout (governance artifacts)

- **Agents governance**: `.agents/` (personas, rules, skills, commands, tools, etc.)
- **Decision records (ADRs)**: `docs/adrs/`
- **User stories**: `docs/user-stories/`
- **Service design packages (SDPs)**: `docs/sdps/`
- **Threat models**: `docs/threat-models/`
- **Change records**: `docs/change-records/`
- **Problem records**: `docs/problem-records/`
- **Runbooks**: `docs/runbooks/`
- **Governance checker** (for humans and agents): `python3 -I scripts/govern_check.py` (Python 3.13+, see
  `scripts/README.md`); tests: `python3 -I -m unittest discover -s scripts/tests`;
  CI on GitHub: `.github/workflows/govern-check.yml`
- **Behaviour tests** (does an agent refuse what the contract forbids?): `evals/README.md`

## Extending agent governance

Add personas, rules, skills, commands, tools, and similar assets from community lists, for example:

- [DietrichGebert/ponytail](https://github.com/DietrichGebert/ponytail)
- [unclebob/ub-mode](https://github.com/unclebob/ub-mode)
- [github/awesome-copilot](https://github.com/github/awesome-copilot)
- [affaan-m/ECC](https://github.com/affaan-m/ECC)
- [mattpocock/skills](https://github.com/mattpocock/skills)
- [addyosmani/agent-skills](https://github.com/addyosmani/agent-skills)
- [wshobson/agents](https://github.com/wshobson/agents)
- [hesreallyhim/awesome-claude-code](https://github.com/hesreallyhim/awesome-claude-code)
- [PatrickJS/awesome-cursorrules](https://github.com/PatrickJS/awesome-cursorrules)
- [ComposioHQ/awesome-codex-skills](https://github.com/ComposioHQ/awesome-codex-skills)

Imports must not override `.agents/AGENTS.md` and must follow `.agents/rules/10-imported-assets.md` (human-reviewed
MR, provenance recorded, license checked).
