"""Hook entry point for every agent tool: `agent_hook.py guard|check [TOOL]`, with the hook payload on stdin.

    guard   before a shell command: exit 2 blocks an approval or merge (.agents/rules/00-no-self-approval.md)
    check   after an edit in docs/ (kiro, agy) or at the end of a turn (other tools): returns govern_check findings

Findings go to stderr with exit code 2. Name a TOOL (cursor, kiro, agy) only if it needs another reply format.

A guard against honest mistakes, not a security boundary: other spellings of a command get past it.
"""

import json
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
ARGS = r"[^;&|\n]*"  # the rest of one shell command
APPROVAL_RE = re.compile(
    rf"\bgh\b{ARGS}\bpr\s+merge\b|\bgh\b{ARGS}\bpr\s+review\b{ARGS}\s(?:--approve|-a)\b"
    rf"|\bgh\s+api\b{ARGS}(?:/merge\b|event=[\"']?APPROVE)|\bglab\b{ARGS}\bmr\s+(?:merge|approve)\b"
    rf"|\baz\s+repos\s+pr\s+set-vote\b{ARGS}\s--vote[\s=]+[\"']?approve"
    rf"|\baz\s+repos\s+pr\s+(?:create|update)\b{ARGS}\s--(?:status[\s=]+[\"']?completed"
    rf"|auto-complete\b(?![\s=]+[\"']?false))")
ASK_RE = re.compile(
    rf"\bgit\b{ARGS}\s(?:push|rebase|restore|clean|reset\s+--hard|worktree\s+(?:remove|prune)"
    rf"|branch\s+(?:-[dD]|--delete))\b"
    rf"|\bgh\b{ARGS}\b(?:pr|issue|release)\s+(?:create|comment|close|edit|delete)\b")
SHELL_RE = re.compile(r"(?<![\w.-])(?:sh|bash|zsh|eval)(?![\w./-])")  # not a file such as x.sh
HEREDOC_RE = re.compile(r"([^\n]*)<<-?[ \t]*(['\"]?)(\w+)\2([^\n]*)\n(?:.*?\n)??[ \t]*\3(?=\n|$)", re.DOTALL)
QUOTED_TEXT_RE = re.compile(r"'[^']*\s[^']*'|\"(?:\\.|[^\"\\$`])*\s(?:\\.|[^\"\\$`])*\"")


def without_text(command: str) -> str:
    """Drop quoted text, such as a commit message or a search, unless a shell may run it."""
    command = command.replace("\\\n", " ")
    command = HEREDOC_RE.sub(lambda m: m[0] if SHELL_RE.search(m[1] + m[4]) else m[1] + m[4], command)
    return command if SHELL_RE.search(command) else QUOTED_TEXT_RE.sub("''", command)


def guard(payload: dict, tool: str) -> int:
    tool_input = payload.get("tool_input") or payload.get("toolInput") or payload
    raw = str(tool_input.get("command") or "")
    command = without_text(raw)
    if APPROVAL_RE.search(command) or re.search(r"\bgh\s+api\b", command) and "mergePullRequest" in raw:
        print("Blocked by .agents/rules/00-no-self-approval.md: only a human approves or merges. Stop here and hand "
              "off to the human with a summary of what needs approving.", file=sys.stderr)
        return 2
    if tool == "cursor" and ASK_RE.search(command):  # the other tools ask through their permission rules
        print(json.dumps({"permission": "ask",
                          "user_message": "This needs your approval (.agents/tools/allowed-tools.md)."}))
    return 0


def edited_root(payload: dict) -> Path | None:
    """The repository or worktree whose docs/ holds the edited file."""
    edit = payload.get("tool_input") or (payload.get("toolCall") or {}).get("args") or {}
    path = Path(payload.get("cwd") or ".", edit.get("path") or edit.get("Path") or "").resolve()
    return next((parent.parent for parent in path.parents if parent.name == "docs"), None)


def git(root: Path | str, *args: str) -> str:
    """The command's output, or "" if it fails."""
    return subprocess.run(["git", "-C", str(root), *args], capture_output=True, text=True).stdout.strip()


def base_commit(root: Path) -> str:
    """Where the branch left the shared trunk, else HEAD, else "" (no commit yet)."""
    for trunk in ("origin/HEAD", "origin/main", "origin/master"):
        if base := git(root, "merge-base", trunk, "HEAD"):
            return base
    return git(root, "rev-parse", "--verify", "--quiet", "HEAD")


def changed_root() -> Path | None:
    """The worktree the agent is in, if its branch or uncommitted work changes files that the checker covers."""
    root = Path(git(".", "rev-parse", "--show-toplevel") or REPO)
    covered = ("--", "docs", ".agents/skills")
    changed = git(root, "status", "--porcelain", *covered) or (
        (base := base_commit(root)) and git(root, "diff", "--name-only", base, *covered))
    return root if changed and (root / "docs").is_dir() else None


def check(payload: dict, tool: str) -> int:
    findings = ""
    failed = payload.get("error") or payload.get("status") in ("aborted", "error")
    if not failed and not payload.get("stop_hook_active"):
        root = edited_root(payload) if tool in ("kiro", "agy") else changed_root()
        if root:
            command = [sys.executable, "-I", str(REPO / "scripts/govern_check.py"), "--root", str(root)]
            if base := base_commit(root):  # without it, a rewritten Accepted record goes unnoticed
                command += ["--base", base]
            done = subprocess.run(command, capture_output=True, text=True)
            if done.returncode:
                findings = f"govern_check reported findings. Fix them, or tell the human:\n{done.stdout}{done.stderr}"
    if tool == "agy":  # replaces the tool's own output, so keep that
        print(json.dumps({"overwriteResult": f"{payload.get('result') or ''}\n\n{findings}"} if findings else {}))
    elif findings and tool == "cursor":
        print(json.dumps({"followup_message": findings}))
    elif findings and tool == "kiro":  # plain output does not reach the agent
        print(json.dumps({"hookSpecificOutput": {"hookEventName": "PostToolUse", "additionalContext": findings}}))
    elif findings:
        print(findings, file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    mode, name = (*sys.argv[1:], "")[:2]
    sys.exit({"guard": guard, "check": check}[mode](json.load(sys.stdin), name))
