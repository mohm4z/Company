"""The task's token use, read from the Claude Code transcripts of the sessions that ran in its worktree.

Every transcript line that carries a `cwd` inside the worktree and a `message.usage` is counted once (by its message id when
it has one: a streamed message is written more than once). Nothing is estimated: a worktree with no transcript reports zeros.
"""
import glob
import json
import os

FIELDS = ("input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens")


def _norm(p):
    return os.path.normcase(os.path.abspath(p)).rstrip("\\/")


def transcripts_root():
    return os.path.join(os.path.expanduser("~"), ".claude", "projects")


def usage(worktree, root=None):
    wt = _norm(worktree)
    total = dict.fromkeys(FIELDS, 0)
    seen, sessions = set(), set()
    for path in glob.glob(os.path.join(root or transcripts_root(), "*", "*.jsonl")):
        try:
            f = open(path, encoding="utf-8", errors="replace")
        except OSError:
            continue
        with f:
            for line in f:
                if '"usage"' not in line or '"cwd"' not in line:
                    continue
                try:
                    e = json.loads(line)
                except ValueError:
                    continue
                cwd = e.get("cwd")
                if not isinstance(cwd, str) or not (_norm(cwd) == wt or _norm(cwd).startswith(wt + os.sep)):
                    continue
                msg = e.get("message") or {}
                u = msg.get("usage") if isinstance(msg, dict) else None
                if not isinstance(u, dict):
                    continue
                key = msg.get("id") or e.get("uuid") or line
                if key in seen:
                    continue
                seen.add(key)
                sessions.add(e.get("sessionId") or path)
                for k in FIELDS:
                    v = u.get(k)
                    if isinstance(v, int) and v > 0:
                        total[k] += v
    total["sessions"] = len(sessions)
    total["messages"] = len(seen)
    return total
