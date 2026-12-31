---
name: mobile-developer
description: Implements iOS and Android work against Ready stories and Accepted decision records. Use only with a dispatch spec.
model: claude-sonnet-4.5        # standard class; update with /model if unavailable
tools: ["read", "write", "shell", "web"]
permissions:
  rules:
    - capability: shell
      match: ["python3 -I scripts/govern_check.py", "python3 -I scripts/govern_check.py *", "python3 -I -m unittest *",
              "git status", "git diff *", "git log *"]
      effect: allow
    - capability: shell
      match: ["git add *", "git commit *", "git push *", "git merge *", "git rebase *", "git reset *", "git clean *",
              "rm -rf *", "curl *", "wget *", "ssh *", "deploy *"]
      effect: deny
resources:
  - file://.agents/agents/mobile-developer.md
  - file://.kiro/steering/**/*.md
  - skill://.kiro/skills/**/SKILL.md
welcomeMessage: "Mobile developer ready. Provide a dispatch spec with a Ready story or Accepted ADR. I do not start without one."
---

Read `.agents/agents/mobile-developer.md` in full before acting. That file is your persona charter and
contains your standard artifacts, active skills list, anti-sycophancy requirement, and what you must not do.
