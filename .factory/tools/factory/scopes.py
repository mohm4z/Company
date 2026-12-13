"""The token's scopes: the one list per role, read from tools/dev-pc/dev-pc.manifest.json «tokenScopes», and a live probe per
scope (item 30: a developer's PC finished setup, then factory inbox got HTTP 401 — the token had Code but not Work Items).

A scope is named as Azure's «Create a new personal access token» dialog names it, «<area>: <level>»; the names live only in
the manifest. This module knows which area each Azure call needs (area_of) and how to prove each area harmlessly:

  token             connectionData: any token Azure accepts reads it, so a refusal is the token itself, not a scope
  Code              read: the repositories; write: a pull request with no branches, which Azure refuses as incomplete
  Work Items        read: a work-item query; write: a work item validated, never saved (validateOnly=true)
  Project and Team  read: the project's teams
  Identity          read: the caller's identity on the identity service
  Process           read: the processes
  Security          read: the Git namespace's access control list

A write is proved by a request Azure cannot carry out: Azure checks the token's scope before it reads the request, so a
401/403 is the scope missing and any other answer (400, 404, 200) is the scope granted. What no harmless request proves (the
«manage» levels, the process's write) says UNVERIFIED in its own line. The token is never seen here: every request goes
through the caller's `call` (azdo.call reads the token file and never prints it).
"""
import json
import os

from . import launcher

MANIFEST = os.path.join(launcher.PLUGIN_ROOT, "tools", "dev-pc", "dev-pc.manifest.json")
ROLES = ("developer", "lead")
OK, NO, SKIP = "✓", "✗", "-"
REFUSED = (401, 403)
TOKEN_REFUSED = (401, 403, 203, 302)            # 203 and 302: Azure's sign-in page answering a token it does not know
FIX = "Edit the token in Azure, tick «%s», Save; the token itself does not change"
GIT_NAMESPACE = "2e9eb7ed-3c0a-47d4-87c1-0ffdd275fd87"   # Azure's «Git Repositories» security namespace
AGAIN = "factory scopes"

# The first prefix a call's path starts with names its area; connectionData needs none.
ROUTES = (("connectionData", None), ("identities", "Identity"), ("accesscontrollists", "Security"),
          ("work/processes", "Process"), ("work/", "Work Items"), ("wit/", "Work Items"), ("git/", "Code"),
          ("policy/", "Code"), ("projects", "Project and Team"))


class Refused(Exception):
    """The list could not be read."""


def _load(path=None):
    try:
        with open(path or MANIFEST, encoding="utf-8") as f:
            return json.load(f)["tokenScopes"]
    except (OSError, ValueError, KeyError) as e:
        raise Refused("the token's scopes are not readable in %s (%s)" % (path or MANIFEST, e))


def listed(role="developer"):
    """[{"scope", "for"}] in the manifest's order."""
    if role not in ROLES:
        raise Refused("no role %r: %s" % (role, ", ".join(ROLES)))
    return list(_load()[role])


def names(role="developer"):
    return [e["scope"] for e in listed(role)]


def optional(role="developer"):
    """The scopes the role may leave out (item 30a): the manifest's «optional»; a fallback covers what they add."""
    return {e["scope"] for e in listed(role) if e.get("optional")}


def area(name):
    return name.split(":", 1)[0].strip()


def level(name):
    return name.split(":", 1)[1].strip().lower()


def needed(area_name, role="developer"):
    """The role's scope for that area, else the lead's (a call only the lead makes), else None."""
    for r in (role, "lead"):
        for n in names(r):
            if area(n) == area_name:
                return n
    return None


def area_of(path, host=None):
    """The area an Azure call needs, by its path (relative, as azdo.call takes it), or None for connectionData."""
    if host == "vssps":
        return "Identity"
    for prefix, name in ROUTES:
        if path.startswith(prefix):
            return name
    return None


def lacks(name):
    return "the token lacks «%s»: %s" % (name, FIX % name)


def refusal(status, path, host=None, role="developer"):
    """For a 401/403: what the token lacks and the fix, naming the scope that call needs; else ""."""
    if status not in REFUSED:
        return ""
    where = area_of(path, host)
    name = needed(where, role) if where else None
    return lacks(name) if name else "Azure refused the token itself: %s" % TOKEN_FIX


TOKEN_FIX = ("it is expired, revoked, mistyped or made for another organisation: make a new one with the scopes `factory "
             "scopes --list` names and paste it into the token file")


# ---- the probe ----

def _ask(call, method, path, **kw):
    """(status, body), or (None, the error's kind) when Azure did not answer."""
    try:
        return call(method, path, **kw)
    except Exception as e:                       # a timeout or a refused connection: never a tick
        return None, type(e).__name__


def _said(status, body):
    if status is None:
        return "no answer (%s): run %s again" % (body, AGAIN)
    msg = ((body or {}).get("message") or "").strip() if isinstance(body, dict) else ""
    return "HTTP %s%s" % (status, " — Azure: %s" % msg[:120] if msg else "")


class _Area:
    """One area's checks: what proves read, what proves write. me: connectionData's caller; project: the pinned project."""

    def __init__(self, call, project, me):
        self.call, self.project, self.me = call, project, me
        self.repo = None

    def read(self, name):
        a = area(name)
        if a == "Code":
            s, b = _ask(self.call, "GET", "git/repositories")
            if s == 200:
                self.repo = next((r.get("id") for r in (b or {}).get("value") or []), None)
            return s, b, "the repositories"
        if a == "Work Items":
            q = {"query": "SELECT [System.Id] FROM WorkItems WHERE [System.Id] = 0"}
            return _ask(self.call, "POST", "wit/wiql", body=q) + ("a work-item query",)
        if a == "Project and Team":
            import urllib.parse
            return _ask(self.call, "GET", "projects/%s/teams?$top=1" % urllib.parse.quote(self.project, safe=""),
                        org_level=True) + ("the project's teams",)
        if a == "Identity":
            return _ask(self.call, "GET", "identities?identityIds=%s" % self.me, org_level=True, host="vssps",
                        version="7.1") + ("your identity",)
        if a == "Process":
            return _ask(self.call, "GET", "work/processes", org_level=True) + ("the processes",)
        if a == "Security":
            return _ask(self.call, "GET", "accesscontrollists/%s?token=repoV2&recurse=false" % GIT_NAMESPACE,
                        org_level=True) + ("the repositories' access control list",)
        raise Refused("no probe for the area %r" % a)

    def write(self, name):
        """(status, body, what) of a write Azure cannot carry out; None when no harmless request proves it (with why)."""
        a = area(name)
        if a == "Code":
            if not self.repo:
                return None, "no repository in the project to ask"
            return _ask(self.call, "POST", "git/repositories/%s/pullrequests" % self.repo, body={}) + (
                "a pull request with no branches, refused as incomplete (nothing made)",)
        if a == "Work Items":
            title = [{"op": "add", "path": "/fields/System.Title", "value": "scope probe"}]
            return _ask(self.call, "POST", "wit/workitems/$Task?validateOnly=true", body=title) + (
                "a work item validated, never saved",)
        return None, "no request that changes nothing proves it"


def _row(name, mark, text):
    return {"scope": name, "mark": mark, "text": text}


def _check(areas, name):
    lv = level(name)
    s, b, what = areas.read(name)
    if s in REFUSED:
        return _row(name, NO, "refused (%s) on %s. %s" % (_said(s, b), what, FIX % name))
    if s not in (200, 201):
        return _row(name, NO, "read not proved: %s on %s" % (_said(s, b), what))
    parts, unproved, why = ["read: %s answered" % what], [], "no request that changes nothing proves it"
    if "write" in lv:
        w = areas.write(name)
        if w[0] is None and len(w) == 2:
            unproved.append("write")
            why = w[1]
        else:
            ws, wb, wwhat = w
            if ws in REFUSED:
                return _row(name, NO, "the write is refused (%s) on %s. %s" % (_said(ws, wb), wwhat, FIX % name))
            if ws is None:
                return _row(name, NO, "write not proved: %s on %s" % (_said(ws, wb), wwhat))
            parts.append("write: %s (HTTP %s)" % (wwhat, ws))
    if "manage" in lv:
        unproved.append("manage")
    if unproved:
        first = "the first pull request shows it" if unproved == ["write"] and area(name) == "Code" else \
            FIRST_USE.get(area(name), "its first use shows it")
        parts.append("%s UNVERIFIED: %s; %s" % (" and ".join(unproved), why, first))
    return _row(name, OK, "; ".join(parts))


# Where a level no harmless request proves is first used, so a refusal there is expected and named (scopes.refusal).
FIRST_USE = {"Code": "the first factory init --apply (the branch policies) shows it",
             "Process": "the first factory setup --apply shows it",
             "Security": "the kit only reads branch security (factory init)"}


def probe(call, project, role="developer"):
    """{"token": {"mark", "text"}, "rows": [{"scope", "mark", "text"}], "done", "missing"}: one row per scope of the role's
    list, in its order. done only when the token and every row are ✓."""
    wanted = names(role)
    s, me = _ask(call, "GET", "connectionData", org_level=True, version="7.1-preview")
    user = ((me or {}).get("authenticatedUser") or {}) if isinstance(me, dict) else {}
    if s in TOKEN_REFUSED or (s == 200 and not user.get("id")):
        token = {"mark": NO, "text": "Azure refused the token itself (%s): %s" % (_said(s, me), TOKEN_FIX)}
        rows = [_row(n, SKIP, "not checked: the token above") for n in wanted]
        return {"token": token, "rows": rows, "done": False, "missing": []}
    if s != 200:
        token = {"mark": NO, "text": "Azure not reached: %s" % _said(s, me)}
        rows = [_row(n, SKIP, "not checked: Azure above") for n in wanted]
        return {"token": token, "rows": rows, "done": False, "missing": []}
    areas = _Area(call, project, user["id"])
    rows = [_check(areas, n) for n in wanted]
    spare = optional(role)
    fors = {e["scope"]: e["for"] for e in listed(role)}
    for r in rows:
        if r["scope"] in spare and r["mark"] == NO and "tick «" in r["text"]:   # item 30a: refused is information, never left
            r["mark"], r["text"] = SKIP, "optional, not granted: %s (tick «%s» to have it)" % (fors[r["scope"]], r["scope"])
    missing = [r["scope"] for r in rows if r["mark"] == NO and "tick «" in r["text"]]
    return {"token": {"mark": OK, "text": "Azure accepts the token"}, "rows": rows,
            "done": all(r["mark"] == OK or (r["scope"] in spare and r["mark"] == SKIP) for r in rows), "missing": missing}


def render(result, role="developer"):
    lines = ["  %s token — %s" % (result["token"]["mark"], result["token"]["text"])]
    lines += ["  %s %s — %s" % (r["mark"], r["scope"], r["text"]) for r in result["rows"]]
    if result["done"]:
        granted = [r for r in result["rows"] if r["mark"] == OK]
        lines.append("All %d needed scopes granted: the token is ready." % len(granted) if len(granted) < len(result["rows"])
                     else "All %d scopes granted: the token is ready." % len(granted))
    elif result["missing"]:
        lines.append("Missing: %s. %s — then run %s%s again." % (
            ", ".join(result["missing"]), "Edit the token in Azure, tick each, Save; the token itself does not change",
            AGAIN, "" if role == "developer" else " --role %s" % role))
    else:
        lines.append("Not done: fix the ✗ line above, then run %s%s again." % (AGAIN, "" if role == "developer" else " --role %s" % role))
    return lines


def list_lines(role="developer"):
    return ["  %s%s — %s" % (e["scope"], " (optional)" if e.get("optional") else "", e["for"]) for e in listed(role)]


def main(role="developer", as_json=False, call=None, project=None, only_list=False, out=print):
    """factory scopes: 0 every scope ✓, 1 a scope ✗ or unproved, 3 the token itself refused (or no token file)."""
    if only_list:
        out("The %s's token scopes (Azure DevOps → User settings → Personal access tokens → New Token → Custom defined):" % role)
        for line in list_lines(role):
            out(line)
        return 0
    if call is None:
        try:
            from . import azdo
        except Exception as e:                   # the token file is read when the client loads; its value never shows
            out("refused: Azure cannot be reached from this PC (%s): factory doctor names the fix" % str(e)[:160])
            return 3
        call, project = azdo.call, azdo.PROJECT
    result = probe(call, project, role)
    if as_json:
        out(json.dumps(result))                  # ASCII: setup.ps1 reads it whatever the console's code page
    else:
        for line in render(result, role):
            out(line)
    if result["token"]["mark"] != OK:
        return 3
    return 0 if result["done"] else 1
