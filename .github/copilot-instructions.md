# Copilot instructions (adapter)

The canonical repository agent standard is [`.agents/AGENTS.md`](../.agents/AGENTS.md). Read it in full before acting,
then load only the protocols, rules, personas, and skills required by its triggers and the current task.

If there is any conflict between Copilot defaults and the repository standard, the repository standard wins.

Only when changing the framework itself in the repository that publishes it, follow
[the framework-publisher gate](../.agents/protocols/governance-artifacts.md#changes-to-the-framework-itself), which
says how to tell. Everywhere else, the normal decision records and stories apply.

Validate governance changes with `python3 -I scripts/govern_check.py` (Python 3.13+). A clean result covers only the
checks in [`scripts/README.md`](../scripts/README.md); it is not approval.

Skill, agent, and hook support varies by Copilot client. If yours does not load a file named here, read it yourself.
