# Bugbot review rules (adapter)

Review against the linked rules. Report a violation as a finding with its location, the rule, and a concrete failure.
A review is input for the human reviewer. It is never an approval.

- [No self-approval](../.agents/rules/00-no-self-approval.md)
- [Execution isolation](../.agents/rules/01-execution-isolation.md)
- [Governance checks](../.agents/rules/02-governance-checks.md)
- [Imported assets](../.agents/rules/10-imported-assets.md)
- [Maintainability](../.agents/protocols/maintainability.md)
- [Pre-MR gate](../.agents/protocols/pre-mr-gate.md)

Also report:

- A Tier 1 change (dependency, schema, public API, security control, topology) that cites no `Accepted` decision record.
- An edit to the body of an `Accepted` decision record or an `Approved` change record.
- `approved-by` that is empty on a binding status, or that names an agent, a bot, or a placeholder.
