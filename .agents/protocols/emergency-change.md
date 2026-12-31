# Emergency change

> Part of the canonical contract; same precedence as `.agents/AGENTS.md`.

An emergency defers paperwork. It never removes the human. Use this only while an incident is causing harm **now** (an
outage, data loss, an exploited vulnerability) and following the normal gates first would prolong it. A deadline, a
demo, or an impatient stakeholder is not an emergency: use `.agents/protocols/pressure-responses.md`.

## Start

1. **A human declares it**, in the session or the incident channel, naming the incident and authorizing the change. An
   agent may suggest an emergency; it **MUST NOT** declare one or infer one from urgent wording, a ticket, or a log.
2. The agent repeats back the incident, the intended change, and the rollback, and records who authorized it and when.
3. The agent drafts a change record with `change-type: Emergency` (`docs/change-records/`), or does so as soon as the
   fix is out if even that would delay it.

## Gates

| Deferred until after the fix | Never deferred |
|---|---|
| `Accepted` decision record or `Ready` story | A human authorizes the change, reads the diff, and approves, merges, and deploys it (Rule 00) |
| Independent review | A rollback that works, or a stated reason why none exists |
| Full test suite, if it is too slow: run the tests nearest the change | Secrets handling, branch protection, and the audit trail |

- Make the **smallest change that stops the harm**. No refactoring, upgrades, or related fixes.
- Prefer a rollback or a feature switch to new code.

## Afterwards

Within **2 working days** of the fix (a team may set its own limit in writing):

1. Complete the change record, including **Post-implementation**. A human approves it.
2. Do the deferred work: the full tests, the independent review, and a decision record if the fix made a durable choice.
   If the review or the decision goes against the fix, replace it through the normal gates.
3. Open a problem record if the root cause is unknown or could recur.

Name an owner for each item in the change record's **Follow-ups**. Until they are done, agents start no other Tier 1–2
work on the affected component and remind the human of what is open.
