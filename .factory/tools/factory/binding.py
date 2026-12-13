"""The task binding: what the launcher bound a claimed task to, kept outside the worktree where no agent can write it.

The launcher writes it at <work>/<pc>/.factory/bindings/<item>.json; the guard only reads it, apart from two append-only records in
its state folder: the revocation marker (sticky: once a claim is lost, nothing is written in that worktree again) and the log of
tool calls and agents that ran.

Item 31: the task runs in the developer's own session. A write is judged by the worktree it lands in (command_guard.py); which task a
session works on is its record <work>/<pc>/.factory/active/<session>.json, written by `factory start` and `factory resume` from the
session id Claude Code gives every command it runs (CLAUDE_CODE_SESSION_ID; the guard reads the same id as the hook's session_id).
"""
import json
import os
import re
import time

ENV_VAR = "FACTORY_BINDING"
SESSION_ENV = "CLAUDE_CODE_SESSION_ID"
ACTIVE_DIR = "active"
SESSION_ID = re.compile(r"^[A-Za-z0-9_-]{1,128}$")


def load(path=None):
    """The binding dict, or None for an unbound session. A binding that exists but cannot be read raises."""
    path = path or os.environ.get(ENV_VAR)
    if not path:
        return None
    with open(path, encoding="utf-8") as f:
        b = json.load(f)
    for key in ("item", "generation", "pc", "profile", "class", "worktree", "paths", "state_dir", "boards"):
        if key not in b:
            raise ValueError("binding misses %s" % key)
    b["_path"] = path
    return b


def save(binding, path):
    data = {k: v for k, v in binding.items() if not k.startswith("_")}
    os.makedirs(os.path.dirname(path), exist_ok=True)
    os.makedirs(data["state_dir"], exist_ok=True)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=1)
    os.replace(tmp, path)


def revoked(binding):
    p = os.path.join(binding["state_dir"], "REVOKED")
    if os.path.exists(p):
        with open(p, encoding="utf-8") as f:
            return f.read().strip() or "revoked"
    return None


def revoke(binding, reason):
    os.makedirs(binding["state_dir"], exist_ok=True)
    p = os.path.join(binding["state_dir"], "REVOKED")
    if not os.path.exists(p):
        with open(p, "w", encoding="utf-8") as f:
            f.write("%s %s\n" % (time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), reason))


def session_id(env=None):
    """This session's id as Claude Code gives it to every command it runs; None outside a session or when it is not a plain id."""
    sid = str((os.environ if env is None else env).get(SESSION_ENV) or "").strip()
    return sid if SESSION_ID.match(sid) else None


def _active_folder(binding_path):
    return os.path.join(os.path.dirname(os.path.dirname(binding_path)), ACTIVE_DIR)   # <pc>/.factory/bindings/x -> <pc>/.factory/active


def activate(binding, session):
    """The session now works on the binding's task, and on that task alone; no other session of the PC keeps the task. Returns the
    record's path, or None when there is no session id."""
    if not session or not SESSION_ID.match(session):
        return None
    folder = _active_folder(binding["_path"])
    os.makedirs(folder, exist_ok=True)
    for name in os.listdir(folder):
        other = os.path.join(folder, name)
        if name != session + ".json" and name.endswith(".json"):
            try:
                with open(other, encoding="utf-8") as f:
                    same = json.load(f).get("item") == binding["item"]
            except (OSError, ValueError):
                same = False
            if same:
                os.remove(other)
    path = os.path.join(folder, session + ".json")
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump({"item": int(binding["item"]), "worktree": binding["worktree"],
                   "at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}, f)
    os.replace(tmp, path)
    return path


def deactivate(binding, session):
    """The session no longer works on the binding's task (factory finish): its record goes when it names that task."""
    if not session or not SESSION_ID.match(session):
        return
    path = os.path.join(_active_folder(binding["_path"]), session + ".json")
    try:
        with open(path, encoding="utf-8") as f:
            mine = json.load(f).get("item") == binding["item"]
    except (OSError, ValueError):
        return
    if mine:
        os.remove(path)


def active(work_root, session):
    """The binding of the task the session works on, or None: its record under any PC folder of the work folder names an item whose
    binding (in that same PC folder, never a path the record gives) exists and is not revoked. A record or a binding that exists but
    cannot be read raises: the guard then refuses."""
    if not session or not SESSION_ID.match(session) or not os.path.isdir(work_root):
        return None
    for pc in sorted(os.listdir(work_root)):
        rec_path = os.path.join(work_root, pc, ".factory", ACTIVE_DIR, session + ".json")
        if not os.path.isfile(rec_path):
            continue
        with open(rec_path, encoding="utf-8") as f:
            item = int(json.load(f)["item"])
        bpath = os.path.join(work_root, pc, ".factory", "bindings", "%d.json" % item)
        if not os.path.exists(bpath):
            return None                                  # pruned after it landed
        b = load(bpath)
        return None if revoked(b) else b
    return None


def record(binding, kind, entry):
    if not binding:
        return
    os.makedirs(binding["state_dir"], exist_ok=True)
    entry = dict(entry, at=time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), kind=kind)
    with open(os.path.join(binding["state_dir"], "session-log.jsonl"), "a", encoding="utf-8") as f:
        f.write(json.dumps(entry) + "\n")
