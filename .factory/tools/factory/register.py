"""The register's commands: the work tracker is the one register (CLAUDE.md «Every task is registered first»).

show      each item as JSON: id, kind, state, title, and its description, acceptance criteria, tags and parent as plain text
          (what the scout reads before a spec). It only reads.
note      a comment on the item's history, from a file (the text is never typed on a command line).
add       items from a JSON file of rows, every row checked before any is sent; a row whose title already exists is kept, so a
          second run creates nothing.
activate  / close: the state moves, revision-checked; close needs a note saying where it was verified.
setup     the kit's fields on the project's inherited process, and each kit type it lacks that NEW_TYPES names, created on its
          backlog level; a dry run unless apply; safe to run again.

Every text sent is scanned first: a key, a token or a password-shaped string stops the command before anything leaves.
"""
import html
import json
import re
import urllib.parse
from html.parser import HTMLParser

from . import boards as B
from . import scopes

KINDS = ("Epic", "Feature", "User Story", "Task", "Bug", "Enhancement")
FIELD_DESCRIPTION = "System.Description"
FIELD_ACCEPTANCE = "Microsoft.VSTS.Common.AcceptanceCriteria"
FIELD_SEVERITY = "Microsoft.VSTS.Common.Severity"
FIELD_HISTORY = "System.History"
SEVERITIES = ("1 - Critical", "2 - High", "3 - Medium", "4 - Low")
ROW_KEYS = {"type", "title", "description", "acceptance", "parent", "tags", "severity", "iteration", "area", "assigned", "pr",
            "_note"}
MAX_TITLE = 255
STATE_ACTIVE, STATE_CLOSED = "Active", "Closed"

# The kit's own fields: reference name, Azure type, what it holds.
KIT_FIELDS = [
    ("Custom.FactoryClaimPC", "string", "the PC that claimed the item"),
    ("Custom.FactoryClaimGeneration", "integer", "the claim's generation; a reclaim raises it"),
    ("Custom.FactoryKey", "string", "the dependency key other items wait on"),
    ("Custom.FactoryPaths", "plainText", "the paths the task may change"),
    ("Custom.FactoryOpenPR", "string", "the task's open pull request"),
    ("Custom.FactoryLanded", "string", "the landing receipt: PR <n> <sha>"),
]
KIT_TYPES = ("Task", "Bug", "User Story", "Enhancement")
# A kit type setup creates when the process lacks it (the lead, 2026-12-12): its look, and the backlog level it goes on, a behavior id
# of the process. A kit type the process lacks and this does not name is skipped.
NEW_TYPES = {
    "Enhancement": {"color": "339947", "icon": "icon_diamond", "backlog": "System.RequirementBacklogBehavior",
                    "description": "anything that is not a defect, done only on the lead's approval"},
}


class Refused(Exception):
    pass


class _Text(HTMLParser):
    def __init__(self):
        super().__init__()
        self.out = []

    def handle_starttag(self, tag, attrs):
        if tag in ("br", "p", "div", "li", "tr"):
            self.out.append("\n")
        if tag == "li":
            self.out.append("- ")

    def handle_data(self, data):
        self.out.append(data)


def plain(text):
    p = _Text()
    p.feed(text or "")
    return re.sub(r"\n{3,}", "\n\n", "".join(p.out)).strip()


def as_html(text):
    return "<br>".join(html.escape(line) for line in (text or "").replace("\r\n", "\n").split("\n"))


def _scan(text, where):
    from .secrets_scan import PATTERNS
    for kind, rx in PATTERNS[:9]:
        if rx.search(text or ""):
            raise Refused("%s holds %s: nothing was sent" % (where, kind))


def parent_of(item):
    if item.get("parent"):
        return int(item["parent"])
    for r in item.get("relations") or []:
        if r.get("rel") == "System.LinkTypes.Hierarchy-Reverse":
            return int(r["url"].rsplit("/", 1)[-1])
    return None


def line(item):
    f = item["fields"]
    return "%s · %s · %s · %s" % (item["id"], f.get("System.WorkItemType", "?"), f.get("System.State", "?"), f.get("System.Title", ""))


def show(boards, ids):
    out, missing = [], []
    for i in ids:
        try:
            item = boards.get(int(i))
        except B.Unreadable as e:
            missing.append("%s: %s" % (i, e))
            continue
        f = item["fields"]
        out.append({"id": item["id"], "kind": f.get("System.WorkItemType"), "state": f.get("System.State"),
                    "title": f.get("System.Title"), "description": plain(f.get(FIELD_DESCRIPTION)),
                    "acceptance": plain(f.get(FIELD_ACCEPTANCE)), "tags": f.get("System.Tags", ""), "parent": parent_of(item)})
    return {"items": out, "missing": missing}


def _write(boards, item_id, fields, tries=2):
    """One revision-checked write; a change in between reads the item again, once."""
    for _ in range(tries):
        item = boards.get(item_id)
        try:
            return boards.update(item_id, fields(item), item["rev"])
        except B.Conflict:
            continue
    raise Refused("item %s changed twice while being written: left as it is" % item_id)


def _read_note(path):
    with open(path, encoding="utf-8") as f:
        text = f.read().strip()
    if not text:
        raise Refused("the note file %s is empty" % path)
    _scan(text, "the note")
    return text


def note(boards, item_id, path):
    text = _read_note(path)
    return {"line": line(_write(boards, item_id, lambda item: {FIELD_HISTORY: as_html(text)}))}


def activate(boards, item_id):
    def fields(item):
        if item["fields"].get("System.State") == STATE_CLOSED:
            raise Refused("item %s is Closed: reopening is the lead's step on the board" % item_id)
        return {"System.State": STATE_ACTIVE}
    return {"line": line(_write(boards, item_id, fields))}


def close(boards, item_id, path):
    """A closed item says where it was verified: the note is required (Project values: Environments)."""
    text = _read_note(path)
    return {"line": line(_write(boards, item_id, lambda item: {"System.State": STATE_CLOSED, FIELD_HISTORY: as_html(text)}))}


def check_rows(rows):
    if not isinstance(rows, list) or not rows:
        raise Refused("the file holds no rows: a JSON list of objects")
    problems = []
    for n, r in enumerate(rows, 1):
        if not isinstance(r, dict):
            problems.append("row %d is not an object" % n)
            continue
        unknown = sorted(set(r) - ROW_KEYS)
        if unknown:
            problems.append("row %d has unknown keys %s" % (n, ", ".join(unknown)))
        if r.get("type") not in KINDS:
            problems.append("row %d: type must be one of %s" % (n, ", ".join(KINDS)))
        title = (r.get("title") or "").strip()
        if not title or len(title) > MAX_TITLE:
            problems.append("row %d: a title of 1 to %d characters" % (n, MAX_TITLE))
        tags = [t.strip() for t in (r.get("tags") or "").split(";") if t.strip()]
        if "finding" in tags and (r.get("type") != "Bug" or r.get("severity") not in SEVERITIES):
            problems.append("row %d: a finding is a Bug with a Severity (%s)" % (n, ", ".join(SEVERITIES)))
        if r.get("severity") is not None and r.get("severity") not in SEVERITIES:
            problems.append("row %d: severity must be one of %s" % (n, ", ".join(SEVERITIES)))
        if r.get("parent") is not None and not str(r["parent"]).isdigit():
            problems.append("row %d: parent is an item id" % n)
        if r.get("pr") is not None and not str(r["pr"]).isdigit():
            problems.append("row %d: pr is a pull request number" % n)
        for key in ("title", "description", "acceptance", "tags"):
            try:
                _scan(r.get(key) or "", "row %d's %s" % (n, key))
            except Refused as e:
                problems.append(str(e))
    if problems:
        raise Refused("nothing was sent: " + "; ".join(problems))


def add(boards, path):
    with open(path, encoding="utf-8") as f:
        rows = json.load(f)
    check_rows(rows)
    current = None
    if any(r.get("iteration") == "current" for r in rows):
        current = boards.current_iteration()
        if not current:
            raise Refused("the current sprint could not be read: give the iteration path, nothing was sent")
    out = []
    for r in rows:
        existing = boards.find(r["type"], r["title"].strip())
        if existing:
            out.append({"title": r["title"], "kept": existing[0]})
            continue
        fields = {"System.Title": r["title"].strip()}
        found = "Found at the lead's review of pull request %d." % int(r["pr"]) if r.get("pr") else ""
        if r.get("description") or found:
            fields[FIELD_DESCRIPTION] = as_html("\n\n".join(x for x in (found, r.get("description") or "") if x))
        if r.get("assigned"):
            fields["System.AssignedTo"] = r["assigned"]
        if r.get("acceptance"):
            fields[FIELD_ACCEPTANCE] = as_html(r["acceptance"])
        if r.get("tags"):
            fields["System.Tags"] = r["tags"]
        if r.get("severity"):
            fields[FIELD_SEVERITY] = r["severity"]
        if r.get("iteration"):
            fields["System.IterationPath"] = current if r["iteration"] == "current" else r["iteration"]
        if r.get("area"):
            fields["System.AreaPath"] = r["area"]
        item = boards.create(r["type"], fields, parent_id=int(r["parent"]) if r.get("parent") else None)
        out.append({"title": r["title"], "created": item["id"]})
    return {"rows": out}


def _refusal(what, status, body, area):
    """What failed, with Azure's own message; when Azure refused the token (401, 403), the scope the lead's list holds for the
    call's area (scopes.py) and the fix, or, with no area (connectionData), the token itself."""
    said = ((body or {}).get("message") or "").strip() if isinstance(body, dict) else ""
    text = "%s: HTTP %s" % (what, status) + (" — Azure: %s" % said[:200] if said else "")
    if status not in scopes.REFUSED:
        return text
    name = scopes.needed(area, "lead") if area else None
    return text + " (%s)" % (scopes.lacks(name) if name else "Azure refused the token itself: " + scopes.TOKEN_FIX)


PROCESS = "Process"


def _ok(status, body, what, area):
    if status not in (200, 201):
        raise Refused(_refusal(what, status, body, area))


def _backlog(call, pid, name, ref, level, apply, steps):
    """The type on its backlog level: kept when it is on it, or on another backlog level already (a type sits on one; setup never
    moves it), else set."""
    path = "work/processes/%s/workitemtypesbehaviors/%s/behaviors" % (pid, ref)
    s, on = call("GET", path, org_level=True)
    _ok(s, on, "the backlog levels of type %s could not be read" % name, PROCESS)
    ids = [(b.get("behavior") or {}).get("id") for b in (on or {}).get("value") or []]
    if level in ids:
        steps.append("type %s, backlog %s: kept" % (name, level))
        return
    other = next((i for i in ids if i and i.endswith("BacklogBehavior")), None)
    if other:
        steps.append("type %s: on backlog %s already, kept (not moved to %s)" % (name, other, level))
        return
    steps.append("type %s, backlog %s: %s" % (name, level, "set" if apply else "would be set"))
    if apply:
        s, b = call("POST", path, org_level=True, body={"behavior": {"id": level}, "isDefault": False})
        _ok(s, b, "type %s could not be put on backlog %s" % (name, level), PROCESS)


def setup(call=None, apply=False, project=None):
    """The kit's fields on the project's process, and the kit types it lacks that NEW_TYPES names, each created on its backlog
    level. The process must be an inherited one (a system process cannot take a field:
    the lead makes an inherited child of it and moves the project, the one step the REST API has no call for). Without apply,
    it only reads and says what it would do."""
    if call is None:
        from . import azdo
        call = azdo.call
        project = azdo.PROJECT
    else:
        project = project or "p"
    steps = []
    # The properties endpoint takes the project's id alone (a name answers 400), so the id is read first.
    s, info = call("GET", "projects/%s" % urllib.parse.quote(project, safe=""), org_level=True)
    if s != 200 or not (info or {}).get("id"):
        raise Refused(_refusal("the project %r could not be read" % project, s, info, "Project and Team"))
    s, props = call("GET", "projects/%s/properties" % info["id"], org_level=True, version="7.1-preview.1")
    pid = next((p["value"] for p in (props or {}).get("value") or [] if p.get("name") == "System.ProcessTemplateType"), None)
    if s != 200 or not pid:
        raise Refused(_refusal("the project's process could not be read", s, props, "Project and Team"))
    s, proc = call("GET", "work/processes/%s" % pid, org_level=True)
    if s != 200:
        raise Refused(_refusal("the process could not be read", s, proc, PROCESS))
    if proc.get("customizationType") != "inherited":
        raise Refused("the project uses the %s process %r: make an inherited child of it, move the project to it (Organization "
                      "settings → Process), then run setup again" % (proc.get("customizationType"), proc.get("name")))
    s, fields = call("GET", "wit/fields", org_level=True)
    _ok(s, fields, "the fields could not be read", PROCESS)
    have = {f["referenceName"] for f in (fields or {}).get("value") or []}
    for ref, kind, about in KIT_FIELDS:
        if ref in have:
            steps.append("field %s: kept" % ref)
            continue
        steps.append("field %s: %s" % (ref, "created" if apply else "would be created"))
        if apply:
            s, b = call("POST", "wit/fields", org_level=True, body={
                "name": ref.split(".", 1)[1], "referenceName": ref, "type": kind, "usage": "workItem", "description": about})
            _ok(s, b, "field %s could not be created" % ref, PROCESS)
    s, types = call("GET", "work/processes/%s/workitemtypes" % pid, org_level=True)
    _ok(s, types, "the process's work item types could not be read", PROCESS)
    by_name = {t["name"]: t for t in (types or {}).get("value") or []}
    for name in KIT_TYPES:
        t, made = by_name.get(name), NEW_TYPES.get(name)
        if not t and not made:
            steps.append("type %s: not in the process, skipped" % name)
            continue
        if not t:
            steps.append("type %s: %s" % (name, "created" if apply else "would be created"))
            if not apply:   # nothing to read on a type that does not exist yet: all it would get is said
                steps.append("type %s, backlog %s: would be set" % (name, made["backlog"]))
                steps.extend("type %s, field %s: would be added" % (name, fref) for fref, _, _ in KIT_FIELDS)
                continue
            s, b = call("POST", "work/processes/%s/workitemtypes" % pid, org_level=True, body={
                "name": name, "description": made.get("description", ""), "color": made["color"], "icon": made["icon"], "isDisabled": False})
            _ok(s, b, "type %s could not be created" % name, PROCESS)
            ref = b["referenceName"]
        else:
            ref = t["referenceName"]
            if t.get("customization") == "system":
                steps.append("type %s: %s" % (name, "inherited" if apply else "would be inherited"))
                if apply:
                    s, b = call("POST", "work/processes/%s/workitemtypes" % pid, org_level=True, body={
                        "name": name, "inheritsFrom": ref, "color": t.get("color"), "icon": t.get("icon"), "isDisabled": False})
                    _ok(s, b, "type %s could not be inherited" % name, PROCESS)
                    ref = b["referenceName"]
        if made:
            _backlog(call, pid, name, ref, made["backlog"], apply, steps)
        s, on = call("GET", "work/processes/%s/workItemTypes/%s/fields" % (pid, ref), org_level=True)
        _ok(s, on, "the fields of type %s could not be read" % name, PROCESS)
        present = {f["referenceName"] for f in (on or {}).get("value") or []}
        for fref, _, _ in KIT_FIELDS:
            if fref in present:
                continue
            steps.append("type %s, field %s: %s" % (name, fref, "added" if apply else "would be added"))
            if apply:
                s, b = call("POST", "work/processes/%s/workItemTypes/%s/fields" % (pid, ref), org_level=True,
                            body={"referenceName": fref, "required": False})
                _ok(s, b, "type %s, field %s could not be added" % (name, fref), PROCESS)
    return {"process": proc.get("name"), "applied": bool(apply), "steps": steps}
