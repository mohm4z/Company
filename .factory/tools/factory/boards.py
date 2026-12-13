"""Boards behind one interface: the real Azure DevOps project, or a file-backed fake for the tests.

Every update is revision-checked (a JSON-patch test of /rev), so of two racing writers exactly one wins and the other gets
Conflict. Reads are never cached: the guard and the launcher read the claim generation fresh every time.
"""
import json
import os
import time

from . import scopes

FIELD_CLAIM_PC = "Custom.FactoryClaimPC"
FIELD_CLAIM_GEN = "Custom.FactoryClaimGeneration"
FIELD_KEY = "Custom.FactoryKey"
FIELD_PATHS = "Custom.FactoryPaths"
READ_TIMEOUT = 8


class Conflict(Exception):
    """The item changed since it was read: the update was not applied."""


class Unreadable(Exception):
    """The item could not be read (network, timeout, permission): treated as a changed claim."""


def open_boards(spec=None):
    spec = spec or os.environ.get("FACTORY_BOARDS", "azure")
    if spec.startswith("fake:"):
        return FakeBoards(spec[5:])
    if spec == "azure":
        return AzureBoards()
    raise ValueError("unknown boards %r" % spec)


def _refused(status, path):
    """For a 401/403, what the token lacks: the scope the call needs and the fix (scopes.refusal); else ""."""
    said = scopes.refusal(status, path)
    return " — " + said if said else ""


class AzureBoards:
    def __init__(self):
        from . import azdo
        self.azdo = azdo

    def get(self, item_id):
        try:
            s, b = self.azdo.call("GET", "wit/workitems/%d?$expand=relations" % int(item_id), timeout=READ_TIMEOUT)
        except Exception as e:                       # a timeout counts as unreadable
            raise Unreadable(str(e)[:120])
        if s != 200:
            raise Unreadable("HTTP %s %s%s" % (s, (b or {}).get("message", "")[:120], _refused(s, "wit/workitems")))
        return {"id": b["id"], "rev": b["rev"], "fields": b.get("fields", {}), "relations": b.get("relations") or []}

    def update(self, item_id, fields, expected_rev, relations=()):
        ops = [{"op": "test", "path": "/rev", "value": expected_rev}]
        ops += [{"op": "add", "path": "/fields/" + k, "value": v} for k, v in fields.items()]
        ops += [{"op": "add", "path": "/relations/-", "value": r} for r in relations]
        s, b = self.azdo.call("PATCH", "wit/workitems/%d" % int(item_id), body=ops)
        if s in (409, 412) or (s == 400 and "rev" in str((b or {}).get("message", "")).lower()):
            raise Conflict("item %s changed since revision %s" % (item_id, expected_rev))
        if s != 200:
            raise RuntimeError("update of %s failed: HTTP %s %s%s" % (item_id, s, (b or {}).get("message", "")[:160],
                                                                     _refused(s, "wit/workitems")))
        return {"id": b["id"], "rev": b["rev"], "fields": b.get("fields", {})}

    def create(self, item_type, fields, parent_id=None):
        ops = [{"op": "add", "path": "/fields/" + k, "value": v} for k, v in fields.items()]
        if parent_id:
            ops.append({"op": "add", "path": "/relations/-", "value": {
                "rel": "System.LinkTypes.Hierarchy-Reverse",
                "url": "https://dev.azure.com/%s/_apis/wit/workItems/%d" % (self.azdo.ORG, int(parent_id))}})
        s, b = self.azdo.call("POST", "wit/workitems/$%s" % item_type.replace(" ", "%20"), body=ops)
        if s != 200:
            raise RuntimeError("create failed: HTTP %s %s%s" % (s, (b or {}).get("message", "")[:160], _refused(s, "wit/workitems")))
        return {"id": b["id"], "rev": b["rev"], "fields": b.get("fields", {})}

    def find(self, item_type, title):
        q = ("SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] = '%s' "
             "AND [System.Title] = '%s' AND [System.State] <> 'Removed' ORDER BY [System.Id]"
             % (item_type.replace("'", "''"), title.replace("'", "''")))
        s, b = self.azdo.call("POST", "wit/wiql", body={"query": q}, timeout=READ_TIMEOUT)
        if s != 200:
            raise Unreadable("HTTP %s %s%s" % (s, (b or {}).get("message", "")[:120], _refused(s, "wit/wiql")))
        return [w["id"] for w in b.get("workItems") or []]

    def children(self, parent_id):
        item = self.get(parent_id)
        ids = [int(r["url"].rsplit("/", 1)[-1]) for r in item["relations"] if r.get("rel") == "System.LinkTypes.Hierarchy-Forward"]
        return [self.get(i) for i in ids]

    def current_iteration(self):
        """The project's default team's current iteration path; unreadable refuses (it is never guessed)."""
        try:
            s, b = self.azdo.call("GET", "work/teamsettings/iterations?$timeframe=current", timeout=READ_TIMEOUT)
        except Exception as e:
            raise Unreadable(str(e)[:120])
        values = (b or {}).get("value") or []
        if s != 200 or len(values) != 1:
            raise Unreadable("the current iteration could not be read: HTTP %s, %d found%s"
                             % (s, len(values), _refused(s, "work/teamsettings/iterations")))
        return values[0]["path"]

    def whoami(self):
        """The token's person (connectionData), {"id", "name"}: the one who claims, never asked."""
        from . import team
        return team.whoami(self.azdo.call, getattr(self.azdo, "PROJECT", None))


class FakeBoards:
    """A JSON file of items; a lock file makes each read-check-write atomic across processes."""

    def __init__(self, path):
        self.path = path
        if not os.path.exists(path):
            self._save({"next": 1000, "items": {}})

    def _load(self):
        with open(self.path, encoding="utf-8") as f:
            return json.load(f)

    def _save(self, data):
        tmp = self.path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=1)
        os.replace(tmp, self.path)

    def _locked(self, fn):
        lock = self.path + ".lock"
        deadline = time.monotonic() + 10
        while True:
            try:
                fd = os.open(lock, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                break
            except FileExistsError:
                if time.monotonic() > deadline:
                    raise Unreadable("fake boards lock held too long")
                time.sleep(0.01)
        try:
            return fn()
        finally:
            os.close(fd)
            os.remove(lock)

    def whoami(self):
        """The stand-in's answer to «who is calling»: the file's "me", or None when it names nobody."""
        return self._locked(lambda: self._load().get("me"))

    def get(self, item_id):
        if os.environ.get("FACTORY_FAKE_UNREADABLE") == "1":
            raise Unreadable("simulated timeout")
        def op():
            item = self._load()["items"].get(str(item_id))
            if item is None:
                raise Unreadable("no item %s" % item_id)
            return json.loads(json.dumps(item))
        return self._locked(op)

    def update(self, item_id, fields, expected_rev, relations=()):
        def op():
            data = self._load()
            item = data["items"].get(str(item_id))
            if item is None:
                raise Unreadable("no item %s" % item_id)
            if item["rev"] != expected_rev:
                raise Conflict("item %s changed since revision %s" % (item_id, expected_rev))
            item["fields"].update(fields)
            item["rev"] += 1
            self._save(data)
            return json.loads(json.dumps(item))
        return self._locked(op)

    def create(self, item_type, fields, parent_id=None):
        def op():
            data = self._load()
            data["next"] += 1
            iid = data["next"]
            f = dict(fields); f["System.WorkItemType"] = item_type
            f.setdefault("System.State", "New")
            item = {"id": iid, "rev": 1, "fields": f, "parent": parent_id}
            data["items"][str(iid)] = item
            self._save(data)
            return json.loads(json.dumps(item))
        return self._locked(op)

    def find(self, item_type, title):
        def op():
            return sorted(i["id"] for i in self._load()["items"].values() if i["fields"].get("System.WorkItemType") == item_type
                          and i["fields"].get("System.Title") == title and i["fields"].get("System.State") != "Removed")
        return self._locked(op)

    def children(self, parent_id):
        def op():
            return [json.loads(json.dumps(i)) for i in self._load()["items"].values() if i.get("parent") == parent_id]
        return self._locked(op)

    def current_iteration(self):
        """The fake's calendar: the file's "current_iteration", or None when the test gives it none."""
        return self._locked(lambda: self._load().get("current_iteration"))
