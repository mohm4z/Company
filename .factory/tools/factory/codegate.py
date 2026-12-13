"""The code gate: a coder writes no source before the developer's own lane spec passes and the second-family reviewer argued it.

  open_gate(...) the session's check (`factory code-gate`): the spec passes lane_spec against the task's worktree, and the task's
                 journal records the argue (answered; or refused, the reviewer out of balance, which the evidence report carries
                 as UNVERIFIED); a task tagged small needs the spec only. It writes code-gate.json in the session's state folder
  refusal(...)  what the guard asks before a coder's write: None when the gate is open for the spec as it is now

The lead reviews no plan: the split he publishes is precise enough to code from, and he reviews the pull request (CLAUDE.md
«No enhancement without the lead's approval»). The gate file lives in the binding's state folder, outside the worktree, where no
agent writes; a spec changed after its gate closes it again until the developer runs the check anew.
"""
import hashlib
import json
import os

from . import journal

GATE_FILE = "code-gate.json"
ARGUED = ("answered", "refused")


class Refused(Exception):
    pass


def spec_rel(feature, item):
    return "specs/%s/tasks/%d/SPEC.md" % (feature, int(item))


def digest(path):
    with open(path, "rb") as f:
        return "sha256:" + hashlib.sha256(f.read()).hexdigest()


def argue_status(journal_path, small=False):
    """What the gate records of the argue: «skipped: small», or the last argue seat's status; None when none counts."""
    if small:
        return "skipped: small"
    seats = [s for s in journal.state(journal_path)["seats"] if s["stage"] == "argue"] if journal_path else []
    last = seats[-1]["status"] if seats else None
    return last if last in ARGUED else None


def open_gate(binding, lane_check, journal_path):
    """lane_check(path, root) -> failures or None (unreadable). Writes the gate file and its spec-check log; raises Refused."""
    wt, state = binding["worktree"], binding["state_dir"]
    spec = os.path.join(wt, *spec_rel(binding.get("feature", "F"), binding["item"]).split("/"))
    log = os.path.join(state, "spec-check.log")
    if not os.path.isfile(spec):
        _log(log, ["no spec at " + spec], 2)
        raise Refused("no lane spec at %s: write it from .claude/skills/spec-feature/SPEC_TEMPLATE.md first" % spec_rel(
            binding.get("feature", "F"), binding["item"]))
    failures = lane_check(spec, wt)
    if failures is None:
        _log(log, ["the spec or the worktree could not be read"], 2)
        raise Refused("the spec or the worktree could not be read")
    _log(log, failures, 1 if failures else 0)
    if failures:
        raise Refused("the lane spec fails %d check(s), the first: %s (log: %s)" % (len(failures), failures[0], log))
    d = digest(spec)
    argued = argue_status(journal_path, binding.get("small"))
    if not argued:
        raise Refused("the spec passes, but the second-family reviewer has not argued it: run `factory argue`, answer each finding "
                      "in the spec, then `factory code-gate` again")
    gate = {"item": int(binding["item"]), "generation": binding["generation"], "spec": spec_rel(binding.get("feature", "F"),
            binding["item"]), "spec_digest": d, "argue": argued}
    os.makedirs(state, exist_ok=True)
    tmp = os.path.join(state, GATE_FILE + ".tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(gate, f, indent=1)
    os.replace(tmp, os.path.join(state, GATE_FILE))
    return gate


def refusal(binding):
    """None when the binding needs no gate or its gate stands for the spec on disk now; else the reason."""
    if not binding or not binding.get("code_gate"):
        return None
    path = os.path.join(binding.get("state_dir") or "", GATE_FILE)
    try:
        with open(path, encoding="utf-8") as f:
            gate = json.load(f)
    except (OSError, ValueError):
        return "no code before the lane spec passes and is argued: run `factory code-gate`"
    if gate.get("item") != binding.get("item") or gate.get("generation") != binding.get("generation"):
        return "the code gate belongs to another claim: run `factory code-gate` again"
    spec = os.path.join(binding["worktree"], *str(gate.get("spec", "")).split("/"))
    try:
        now = digest(spec)
    except OSError:
        return "the lane spec is gone: run `factory code-gate` again"
    if now != gate.get("spec_digest"):
        return "the lane spec changed after its gate: run `factory code-gate` again"
    return None


def _log(path, lines, code):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write("".join("FAIL %s\n" % l for l in lines) + "exit=%d\n" % code)
