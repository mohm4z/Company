"""The six hooks. Each reads the event from standard input and answers on standard output; PreToolUse and UserPromptSubmit
fail closed (any error is a refusal), the others never stop work because of their own failure.
"""
import json
import os
import re
import sys

from . import binding as BND
from . import boards as B
from . import claims, evidence, policy, secrets_scan

AGENTS_DIR_ENV = "FACTORY_AGENTS_DIR"
TREE_HASH_ENV = "FACTORY_SKIP_TREE"          # tests only: compare evidence by a given tree instead of git


def _out(obj):
    sys.stdout.write(json.dumps(obj))
    sys.stdout.flush()


def _pre_deny(reason):
    _out({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny", "permissionDecisionReason": reason}})
    return 0


def _agent_model(subagent_type):
    """The model pinned in the agent definition's front matter, or None."""
    d = os.environ.get(AGENTS_DIR_ENV) or os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))), ".claude", "agents")
    name = str(subagent_type or "").split(":")[-1]
    p = os.path.join(d, name + ".md")
    if not os.path.exists(p):
        return None
    with open(p, encoding="utf-8") as f:
        head = f.read(2000)
    m = re.search(r"^model:\s*([\w.\-]+)", head, re.M)
    return m.group(1) if m else None


def pre_skill_shell_command(event):
    """A command a skill injects while it loads runs without PreToolUse: the same policy decides it, and this event can
    only block (Claude Code v2.1.332 or later)."""
    try:
        b = BND.load()
    except Exception as e:
        return _deny_as("PreSkillShellCommand", "the session binding cannot be read (%s): nothing runs" % str(e)[:80])
    if b:
        b["_revoked"] = BND.revoked(b)
    d = _confirmed(policy.decide(event, b), b)
    BND.record(b, "skill-shell", {"skill": event.get("command_name"), "source": event.get("command_source"),
                                  "decision": d.decision, "reason": d.reason})
    if d.decision != policy.ALLOW:
        return _deny_as("PreSkillShellCommand", d.reason)
    if b and d.needs_claim:                # no PostToolUse follows a skill's command: an allowed write makes the evidence stale here
        _touch(b, "skill:%s" % (event.get("command_name") or "?"))
    return 0


def _touch(b, what):
    os.makedirs(b["state_dir"], exist_ok=True)
    with open(os.path.join(b["state_dir"], "TOUCHED"), "w", encoding="utf-8") as f:
        f.write(str(what))


def _confirmed(d, b):
    """An allowed write goes ahead only while the claim still holds on Boards; a lost claim revokes the binding."""
    if d.decision == policy.ALLOW and d.needs_claim:
        lost = claims.confirm(B.open_boards(b["boards"]), b)
        if lost:
            BND.revoke(b, lost)
            return policy.deny("the claim on item %s no longer holds: %s. This session stops writing." % (b["item"], lost))
    return d


def _deny_as(event_name, reason):
    _out({"hookSpecificOutput": {"hookEventName": event_name, "permissionDecision": "deny", "permissionDecisionReason": reason}})
    return 0


def pre_tool_use(event):
    try:
        b = BND.load()
    except Exception as e:
        return _pre_deny("the session binding cannot be read (%s): nothing runs" % str(e)[:80])
    if b:
        b["_revoked"] = BND.revoked(b)
    model = _agent_model((event.get("tool_input") or {}).get("subagent_type")) if event.get("tool_name") in policy.AGENT_TOOLS else None
    d = _confirmed(policy.decide(event, b, agent_def_model=model), b)
    BND.record(b, "pre", {"tool": event.get("tool_name"), "agent": event.get("agent_type"), "decision": d.decision, "reason": d.reason})
    if d.decision != policy.ALLOW:
        return _pre_deny(d.reason)
    if b and b.get("auto_allow"):
        _out({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "allow", "permissionDecisionReason": d.reason}})
    return 0


def user_prompt_submit(event):
    reason = secrets_scan.scan_prompt(event.get("prompt", ""), event.get("cwd") or os.getcwd())
    if reason:
        _out({"decision": "block", "reason": reason,
              "hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "suppressOriginalPrompt": True}})
    return 0


def session_start(event):
    try:
        b = BND.load()
    except Exception as e:
        ctx = "The session binding cannot be read (%s): every write and command is refused." % str(e)[:80]
        b = None
    else:
        if not b:
            ctx = "This session is not bound to a claimed item: it reads only. Start work through the factory launcher."
        else:
            ctx = ("Bound to item %(item)s (claim generation %(generation)s on %(pc)s) as the %(profile)s profile. "
                   "Write only inside: %(paths)s. Spec: %(spec)s. Evidence: run `factory verify`, then write the report in "
                   "the shape RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS." %
                   dict(b, paths=", ".join(b["paths"]) or "nothing", spec=b.get("spec", "specs/<feature>/tasks/<item>/SPEC.md")))
    _out({"hookSpecificOutput": {"hookEventName": "SessionStart", "additionalContext": ctx}})
    return 0


def post_tool_use(event):
    try:
        b = BND.load()
    except Exception:
        return 0
    if not b or event.get("tool_name") not in policy.WRITE_TOOLS | {"Bash"}:
        return 0
    _touch(b, (event.get("tool_input") or {}).get("file_path") or "bash")
    return 0


QUESTION_ENDS = ("?", "؟")


def _asks(message):
    """The turn ends on a question to the developer: the last non-empty line of the session's message ends with ? or ؟ (closing
    marks after it, such as ** or », aside)."""
    lines = [line.strip() for line in str(message or "").splitlines() if line.strip()]
    return bool(lines) and lines[-1].rstrip("*_)»\"'` ").endswith(QUESTION_ENDS)


def _code_written(b):
    """Whether the coder has written: the worktree differs from the task's base (committed since it, staged, unstaged or untracked)
    in a file outside the task's spec folder and .verify/. When git cannot answer, a change is assumed and the evidence is asked
    for, as before item 31b."""
    import subprocess
    wt, base = b["worktree"], b.get("base_sha") or "HEAD"
    try:
        runs = [subprocess.run(["git", "-C", wt] + args, capture_output=True, text=True, timeout=30)
                for args in (["diff", "--name-only", base], ["ls-files", "--others", "--exclude-standard"])]
    except (OSError, subprocess.SubprocessError):
        return True
    if any(r.returncode != 0 for r in runs):
        return True
    own = ("specs/%s/tasks/%s/" % (b.get("feature", "F"), b["item"]), ".verify/")
    return any(name and not name.startswith(own) for r in runs for name in r.stdout.splitlines())


def _session_binding(event):
    """The binding of the task this session works on (item 31): the launcher's environment when a session was started with one,
    else the session's own record under the work folder."""
    b = BND.load()
    if b is None and event.get("session_id"):
        from . import identity
        b = BND.active(identity.work_root(), str(event.get("session_id")))
    return b


def stop(event):
    """Item 31b: the evidence is asked for only when the session ends a turn on work that needs it, never on a question or before
    code. All must hold: the session works on a writer's task (class W) and something was run or written (TOUCHED); the message
    lists no UNVERIFIED; it does not end on a question to the developer (_asks); the coder has written (_code_written); and the
    evidence for the files as they are now is missing or not green. Asked once (stop_hook_active). `factory finish` verifies again
    whatever this hook said."""
    try:
        b = _session_binding(event)
    except Exception:
        return 0
    if not b or b["class"] != "W" or not os.path.exists(os.path.join(b["state_dir"], "TOUCHED")):
        return 0
    message = event.get("last_assistant_message") or ""
    if "UNVERIFIED" in message or _asks(message) or not _code_written(b):
        return 0
    ev_path = os.path.join(b["worktree"], ".verify", "evidence.json")
    current = os.environ.get(TREE_HASH_ENV)
    if os.path.exists(ev_path):
        try:
            with open(ev_path, encoding="utf-8") as f:
                ev = json.load(f)
            if current is None:
                from .gitutil import tree_hash
                current = tree_hash(b["worktree"])
            if ev.get("tree") == current and ev.get("ok"):
                return 0
            if ev.get("tree") == current:
                why = "the evidence for these files is not green"
            else:
                why = "the evidence was made on tree %s, the files are now %s" % (ev.get("tree", "?")[:12], current[:12])
        except Exception as e:
            why = "the evidence cannot be read (%s)" % str(e)[:80]
    else:
        why = "no evidence was made"
    if event.get("stop_hook_active"):
        BND.record(b, "stop", {"ended_without_evidence": why})
        return 0
    _out({"decision": "block", "reason": "Before you finish: %s. Run `factory verify` and report its counts, or list what "
          "was not checked under UNVERIFIED. (Asked once; a clarification may end the session.)" % why})
    return 0


def subagent_stop(event):
    msg = event.get("last_assistant_message") or ""
    art = evidence.find_artifact(msg)
    if art is not None:
        errs = evidence.schema_errors(art)
        if errs:
            _out({"systemMessage": "The %s artifact does not match its schema: %s (advisory; checked again at publication)"
                  % (art.get("artifact_type"), "; ".join(errs))})
        return 0
    missing = evidence.missing_sections(msg)
    if missing and len(missing) < len(evidence.SECTIONS):
        _out({"systemMessage": "The hand-off misses: %s (advisory; checked again at publication)" % ", ".join(missing)})
    return 0


EVENTS = {"PreToolUse": pre_tool_use, "PreSkillShellCommand": pre_skill_shell_command, "UserPromptSubmit": user_prompt_submit,
          "SessionStart": session_start, "PostToolUse": post_tool_use, "Stop": stop, "SubagentStop": subagent_stop}
FAIL_CLOSED = {"PreToolUse", "PreSkillShellCommand", "UserPromptSubmit"}


def main(name):
    try:
        raw = sys.stdin.buffer.read().decode("utf-8", errors="replace")
        event = json.loads(raw or "{}")
        return EVENTS[name](event)
    except Exception as e:
        if name in FAIL_CLOSED:
            sys.stderr.write("factory %s hook failed closed: %s\n" % (name, str(e)[:160]))
            return 2
        return 0
