"""The task's stage journal: which stages are done, which reviewer seats answered, how many fix rounds ran, why a stage stopped.

One file per task on the PC (`<pc>/.factory/journal/<item>.jsonl`), outside the worktree, kept across claims and sessions:
  - the log a line points to is written before the line, and a stage is done only with its log on disk;
  - each line is one JSON object closed by LF (json escapes U+2028 and U+2029, which would split a line elsewhere);
  - a last line with no LF is a write that was cut: it counts as absent; a malformed line anywhere else stops the read,
    never guessed around;
  - the file is only appended to.
A run that stops starts again as a new run at the first stage with no `done` line (`resume`); at most MAX_FIXES fix rounds,
a third is refused and goes to the lead (docs/team-rules.md «Discipline»).
"""
import datetime
import json
import os

STAGES = ["spec", "argue", "code", "verify", "hunt", "refute", "fix", "gate"]
SKIPPED_WHEN_SMALL = {"argue", "hunt", "refute"}      # a small task: code and verify still run (pipeline-and-workers.md)
MAX_FIXES = 2
EVENTS = {"done", "seat", "stopped", "reported", "cost", "synced"}
VOIDED_BY_SYNC = {"verify", "hunt", "refute", "gate"}   # a merged-in target changes the tree they were about
SEAT_STATUS = {"answered", "silent", "not-asked", "refused"}
SNIPPET = 4000


class JournalError(Exception):
    pass


def path_for(pc_dir, item):
    return os.path.join(pc_dir, "journal", "%d.jsonl" % int(item))


def _now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds")


def _append(path, entry):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    line = json.dumps(entry, ensure_ascii=True, sort_keys=True)
    assert "\n" not in line and "\r" not in line
    with open(path, "ab") as f:
        f.write(line.encode("ascii") + b"\n")
        f.flush()
        os.fsync(f.fileno())
    return entry


def _valid(e):
    if not isinstance(e, dict) or e.get("event") not in EVENTS or not isinstance(e.get("at"), str):
        return False
    if e["event"] in ("done", "stopped") and e.get("stage") not in STAGES:
        return False
    if e["event"] == "done" and not (isinstance(e.get("log"), str) and e["log"]):
        return False
    if e["event"] == "seat" and (e.get("status") not in SEAT_STATUS or not isinstance(e.get("asked"), int)):
        return False
    if "round" in e and not (isinstance(e["round"], int) and e["round"] >= 0):
        return False
    return True


def entries(path):
    """Every whole, valid line in order. A cut last line is absent; any other malformed line raises JournalError."""
    if not os.path.exists(path):
        return []
    with open(path, "rb") as f:
        data = f.read()
    lines = data.split(b"\n")
    tail = lines.pop()                                  # the bytes after the last LF: a cut write, or empty
    out = []
    for n, raw in enumerate(lines, 1):
        try:
            e = json.loads(raw.decode("ascii"))
        except (UnicodeDecodeError, ValueError):
            raise JournalError("line %d of %s is not one JSON object: the journal is not read past it" % (n, path))
        if not _valid(e):
            raise JournalError("line %d of %s is not a journal entry: %s" % (n, path, raw[:120].decode("ascii", "replace")))
        out.append(e)
    del tail
    return out


def done(path, stage, log, round=0, note=None):
    """A stage done, with its log already on disk and not empty (log first, then the line)."""
    if stage not in STAGES:
        raise JournalError("unknown stage %r (the stages: %s)" % (stage, ", ".join(STAGES)))
    if not os.path.isfile(log) or os.path.getsize(log) == 0:
        raise JournalError("no log at %s: a stage is done only with its log written first" % log)
    if stage == "fix":
        rounds = fix_rounds(entries(path))
        if round in rounds:
            raise JournalError("fix round %d is already done" % round)
        if round < 1 or round > MAX_FIXES:
            raise JournalError("fix round %d refused: at most %d fix rounds; what still stands goes to the lead at the gate"
                               % (round, MAX_FIXES))
        if round != len(rounds) + 1:
            raise JournalError("fix round %d before round %d" % (round, len(rounds) + 1))
    e = {"event": "done", "stage": stage, "log": os.path.abspath(log), "round": int(round), "at": _now()}
    if note:
        e["note"] = str(note)[:200]
    return _append(path, e)


def seat(path, stage, reviewer, status, asked, answer=None):
    """One machine status line per reviewer call: answered, silent (asked, no answer), not-asked, refused (balance, quota)."""
    if status not in SEAT_STATUS:
        raise JournalError("unknown seat status %r" % status)
    e = {"event": "seat", "stage": stage, "reviewer": reviewer, "status": status, "asked": int(asked), "at": _now()}
    if answer:
        e["answer"] = os.path.abspath(answer)
    return _append(path, e)


def stopped(path, stage, round, why, folder):
    """A stage that stopped: stop-r<round>-<k>.md in the task's folder (written first), then the line."""
    os.makedirs(folder, exist_ok=True)
    k = 1 + sum(1 for e in entries(path) if e["event"] == "stopped" and e.get("round") == round)
    note = os.path.join(folder, "stop-r%d-%d.md" % (round, k))
    with open(note, "w", encoding="utf-8") as f:
        f.write("# %s stopped (round %d)\n\n%s\n" % (stage, round, str(why)[:SNIPPET]))
    return _append(path, {"event": "stopped", "stage": stage, "round": int(round), "log": note, "at": _now()})


def reported(path, round, text, folder):
    os.makedirs(folder, exist_ok=True)
    note = os.path.join(folder, "report-r%d.md" % round)
    with open(note, "w", encoding="utf-8") as f:
        f.write(str(text)[:SNIPPET] + "\n")
    return _append(path, {"event": "reported", "round": int(round), "log": note, "at": _now()})


def synced(path, commit, status):
    """The target was merged into the task branch: the verify, the hunt, the refute and the gate run again."""
    return _append(path, {"event": "synced", "commit": str(commit), "status": str(status), "at": _now()})


def cost(path, totals):
    """The task's token use as the transcripts give it (factory cost), one line per reading."""
    e = {"event": "cost", "at": _now()}
    e.update({k: int(v) for k, v in totals.items() if isinstance(v, int)})
    return _append(path, e)


def fix_rounds(es):
    return sorted(e["round"] for e in es if e["event"] == "done" and e["stage"] == "fix")


def state(path, small=False):
    """What the journal says: the stages done, the fix rounds, the seats, and the first stage still to run."""
    es = entries(path)
    last_sync = max([i for i, e in enumerate(es) if e["event"] == "synced"], default=-1)
    finished = {e["stage"] for i, e in enumerate(es) if e["event"] == "done" and e["stage"] != "fix"
                and not (i < last_sync and e["stage"] in VOIDED_BY_SYNC)}
    rounds = fix_rounds(es)
    todo = [s for s in STAGES if not (small and s in SKIPPED_WHEN_SMALL) and s != "fix" and s not in finished]
    return {"done": [s for s in STAGES if s in finished], "fix_rounds": rounds, "fixes_left": MAX_FIXES - len(rounds),
            "seats": [{k: e[k] for k in ("stage", "reviewer", "status", "asked")} for e in es if e["event"] == "seat"],
            "stopped": [{k: e[k] for k in ("stage", "round", "log")} for e in es if e["event"] == "stopped"],
            "next": todo[0] if todo else None, "small": bool(small)}
