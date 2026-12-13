"""publish: the lead's idempotent creation of a Feature's split on Boards, reconciled before anything is created.

The split file names each task by a stable key. Publishing again changes nothing when Boards already matches. For each key:
- absent on Boards: created under the parent, its key, paths, dependency kind and acceptance in its fields;
- present and equal to the intended payload at the recorded revision: reused;
- present but different, or moved past the recorded revision: STOP, for a reviewed amendment (never overwritten);
- on Boards but no longer in the split: retired when idle; STOP when it has a live claim, an open PR or landed work.
The plan is computed first and applied only when it holds no STOP, so a refused publish writes nothing.
"""
import html
import json
import re

from . import boards as B

FIELDS = {"title": "System.Title", "description": "System.Description", "acceptance": "Microsoft.VSTS.Common.AcceptanceCriteria",
          "iteration": "System.IterationPath", "area": "System.AreaPath", "tags": "System.Tags", "paths": B.FIELD_PATHS,
          "assigned_to": "System.AssignedTo"}
REQUIRED = ("key", "title", "acceptance", "paths", "dependency_kind")
DEPENDENCY_KINDS = {"none", "code", "contract", "data", "order"}
# The split is precise enough to code from: no plan comes back to the lead before the pull request (CLAUDE.md «No enhancement
# without the lead's approval»). A task's acceptance names the story's AC-n it covers; no text of it leaves a point open.
AC = re.compile(r"\bAC-[0-9]+\b")
OPEN_POINT = re.compile(r"(?i)\b(tbd|todo|tbc|etc|and so on|as needed|if needed|where needed|if possible|maybe|perhaps|"
                        r"or similar|something like|to be decided|to be confirmed|properly|appropriate(?:ly)?)\b|\?|\.\.\.|…")
WHOLE_REPO = {"*", "**", "**/*", "./**", "/**"}


class PublishRefused(Exception):
    def __init__(self, stops):
        super().__init__("; ".join(stops))
        self.stops = stops


def load_split(path):
    with open(path, encoding="utf-8") as f:
        split = json.load(f)
    errs = []
    if not split.get("feature"):
        errs.append("the split names no feature")
    keys = set()
    for i, t in enumerate(split.get("tasks") or []):
        for r in REQUIRED:
            if not t.get(r):
                errs.append("task %d misses %s" % (i + 1, r))
        if t.get("key") in keys:
            errs.append("key %s twice" % t.get("key"))
        keys.add(t.get("key"))
        if t.get("dependency_kind") and t["dependency_kind"] not in DEPENDENCY_KINDS:
            errs.append("task %s: dependency kind %s is not one of %s" % (t.get("key"), t["dependency_kind"], sorted(DEPENDENCY_KINDS)))
        for d in t.get("depends_on") or []:
            if d not in {x.get("key") for x in split["tasks"]}:
                errs.append("task %s depends on unknown key %s" % (t.get("key"), d))
        errs.extend("task %s: %s" % (t.get("key"), e) for e in vague(t, split))
    if not split.get("tasks"):
        errs.append("the split has no tasks")
    if errs:
        raise PublishRefused(errs)
    return split


def vague(task, split):
    """What would leave the developer's agent guessing: an acceptance naming no AC-n, an open point in the title, the
    acceptance or the description, a path that is the whole repository, a task assigned to no one."""
    out = []
    acceptance = str(task.get("acceptance") or "")
    if acceptance and not AC.search(acceptance):
        out.append("its acceptance names no AC-n of the story («covers AC-1, AC-3: …»)")
    for field in ("title", "acceptance", "description"):
        m = OPEN_POINT.search(str(task.get(field) or ""))
        if m:
            out.append("its %s leaves an open point («%s»): decide it before publishing" % (field, m.group(0)))
    if any(str(p).strip() in WHOLE_REPO for p in task.get("paths") or []):
        out.append("a path is the whole repository: name the folders the task may change")
    if not (task.get("assigned_to") or split.get("assigned_to")):
        out.append("assigned to no one (assigned_to: the developer, by name)")
    return out


def payload(task, split):
    f = {B.FIELD_KEY: task["key"]}
    for k, ref in FIELDS.items():
        v = task.get(k, split.get(k)) if k in ("iteration", "area", "assigned_to") else task.get(k)
        if v is None:
            continue
        if k == "paths":
            v = "\n".join(v)
        elif k == "tags":
            v = "; ".join(v)
        elif k == "description":
            deps = task.get("depends_on") or []
            v = "%s\n\nDependency: %s%s" % (v, task["dependency_kind"], (" on " + ", ".join(deps)) if deps else "")
        f[ref] = v
    if "description" not in task:
        deps = task.get("depends_on") or []
        f["System.Description"] = "Dependency: %s%s" % (task["dependency_kind"], (" on " + ", ".join(deps)) if deps else "")
    return f


def _canon(field, value):
    """Boards rewrites some fields (HTML in rich text, the order of tags): compare what they mean."""
    if field == "System.AssignedTo":
        v = value.get("uniqueName") if isinstance(value, dict) else value
        return str(v or "").strip().lower()
    s = str(value or "")
    if field == "System.Tags":
        return sorted(t.strip().lower() for t in s.split(";") if t.strip())
    if field in ("System.Description", "Microsoft.VSTS.Common.AcceptanceCriteria"):
        s = re.sub(r"<br\s*/?>|</(?:div|p|li)>", "\n", s)
        s = html.unescape(re.sub(r"<[^>]+>", "", s))
    return " ".join(s.split())


def _differs(intended, current):
    return {k: (current.get(k), v) for k, v in intended.items() if _canon(k, current.get(k)) != _canon(k, v)}


def plan(boards, split, recorded=None):
    """The actions publish would take, and the stops that refuse it. recorded: {key: rev} from the last publish."""
    recorded = recorded or {}
    parent = int(split["feature"])
    existing = {}
    for child in boards.children(parent):
        key = child["fields"].get(B.FIELD_KEY)
        if key:
            existing[key] = child
    actions, stops = [], []
    wanted = {t["key"]: t for t in split["tasks"]}
    for key, task in wanted.items():
        intended = payload(task, split)
        cur = existing.get(key)
        if cur is None:
            actions.append(("create", key, intended))
            continue
        if cur["fields"].get("System.State") == "Removed":
            stops.append("task %s was retired (item %s): restore it on Boards, or give the task a new key" % (key, cur["id"]))
            continue
        diff = _differs(intended, cur["fields"])
        moved = key in recorded and cur["rev"] != recorded[key]
        if not diff and not moved:
            actions.append(("reuse", key, cur["id"]))
        elif diff:
            stops.append("task %s (item %s) differs on Boards in %s: a reviewed amendment, not a republish" % (key, cur["id"], ", ".join(sorted(diff))))
        else:
            stops.append("task %s (item %s) changed since revision %s (now %s): reconcile first" % (key, cur["id"], recorded[key], cur["rev"]))
    for key, cur in existing.items():
        if key in wanted:
            continue
        f = cur["fields"]
        if f.get(B.FIELD_CLAIM_PC) or f.get("System.State") not in ("New", "Ready", "Removed") or f.get("Custom.FactoryOpenPR") or f.get("Custom.FactoryLanded"):
            stops.append("task %s (item %s) left the split but has a live claim, an open PR or landed work: the lead reconciles it" % (key, cur["id"]))
        elif f.get("System.State") != "Removed":
            actions.append(("retire", key, cur["id"]))
    return actions, stops


def publish(boards, split, recorded=None, dry_run=False):
    actions, stops = plan(boards, split, recorded)
    if stops:
        raise PublishRefused(stops)
    result = {}
    for kind, key, arg in actions:
        if dry_run:
            result[key] = {"action": kind}
            continue
        if kind == "create":
            item = boards.create(split.get("item_type", "Task"), arg, parent_id=int(split["feature"]))
            if split.get("state") and item["fields"].get("System.State") != split["state"]:
                item = boards.update(item["id"], {"System.State": split["state"]}, item["rev"])
            result[key] = {"action": "created", "id": item["id"], "rev": item["rev"]}
        elif kind == "reuse":
            item = boards.get(arg)
            result[key] = {"action": "reused", "id": arg, "rev": item["rev"]}
        elif kind == "retire":
            item = boards.get(arg)
            new = boards.update(arg, {"System.State": "Removed"}, item["rev"])
            result[key] = {"action": "retired", "id": arg, "rev": new["rev"]}
    return result
