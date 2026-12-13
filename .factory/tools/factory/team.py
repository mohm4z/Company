"""The team: who is on it, and which of their PCs are ready.

The roster is the Azure team's members: the team factory.json names ("team"), else the project's default team. It is read
through the current sprint's capacities, which the Work Items scope answers, and through the team's members API when the
token allows it. The caller is connectionData's authenticated user.

The PC registry is one Task, «Team PCs», tagged factory-pcs, found or made on first use: its description holds one line per
person and PC, «<display name> — <pc> — ready — <yyyy-mm-dd>, kit <short commit of .factory>»: the token's person and the
computer's name (identity.this_pc), both never asked. factory doctor writes this PC's line when no check FAILs; the line is
replaced in place, by a revision-checked update read again once on a conflict. factory team reads both, never writes.
A line written before the ruling reads the other way round, «<folder pc> — <name> — …»: it is read by the member it names,
and doctor rewrites the person's old lines in the new order (this PC's old one, by the clone's old folder name, replaced).
"""
import json
import re
import subprocess

from . import boards as B
from . import launcher, register, scopes, selection

REGISTRY_TITLE = "Team PCs"
REGISTRY_TAG = "factory-pcs"
REGISTRY_HEAD = ("One line per person and PC that passed factory doctor with no FAIL: <name> — <pc> — ready — <date>, "
                 "kit <commit>. Written by factory doctor, read by factory team; never edited by hand.")
OLD_HEAD = ("One line per person and PC that passed factory doctor with no FAIL: <pc> — <name> — ready — <date>, "
            "kit <commit>. Written by factory doctor, read by factory team; never edited by hand.")
LINE = re.compile(r"^(?P<name>\S.*?) — (?P<pc>[^—]+?) — ready — (?P<date>\d{4}-\d{2}-\d{2}), kit (?P<kit>\S+)$")


class Unread(Exception):
    """The roster or the caller could not be read: the message names what answered what."""


def configured_team(root=None):
    """factory.json's "team", or None for the project's default team (no factory.json: the default team too)."""
    try:
        return selection.load_config(root or launcher.PROJECT_ROOT).get("team") or None
    except (OSError, ValueError):
        return None


def _is_mail(value):
    return "@" in (value or "")


def _a_name(*values):
    """The first value that is a person's name, never a sign-in e-mail."""
    return next((v for v in values if v and not _is_mail(v)), None)


def _name_elsewhere(call, uid, project):
    """When connectionData gives the sign-in e-mail as the name (item 28a): the identity service's names, then the team's
    roster entry for the same id. None when neither knows more."""
    try:
        s, b = call("GET", "identities?identityIds=%s" % uid, org_level=True, host="vssps", version="7.1")
        if s == 200:
            for v in (b or {}).get("value") or []:
                found = _a_name(v.get("customDisplayName"), v.get("providerDisplayName"))
                if found:
                    return found
    except Exception:
        pass
    if project:
        try:
            for m in read_roster(call, project)["members"]:
                if m.get("id") == uid and _a_name(m.get("name")):
                    return m["name"]
        except Exception:
            pass
    return None


def whoami(call, project=None):
    """The token's person: connectionData's authenticated user, {"id", "name", "mail"}. The kit never asks a person's name.
    "name" is what people see: the display name, never the sign-in e-mail when any reader knows the name; "mail" is only a
    matching key (a work item's uniqueName)."""
    s, me = call("GET", "connectionData", org_level=True, version="7.1-preview")
    user = (me or {}).get("authenticatedUser") or {}
    if s != 200 or not user.get("id"):
        raise Unread("connectionData: HTTP %s%s" % (s, _refused(s, "connectionData")))
    given = (user.get("customDisplayName"), user.get("providerDisplayName"))
    mail = ((user.get("properties") or {}).get("Account") or {}).get("$value") or next((v for v in given if _is_mail(v)), "")
    name = _a_name(*given) or _name_elsewhere(call, user["id"], project) or next((v for v in given if v), None) or mail \
        or user["id"]
    return {"id": user["id"], "name": name, "mail": mail}


def _refused(status, path):
    """For a 401/403, what the token lacks and the fix, naming the scope this call needs (scopes.refusal); else ""."""
    said = scopes.refusal(status, path)
    return " — " + said if said else ""


def _member(m):
    return {"id": m.get("id"), "name": m.get("displayName") or m.get("uniqueName") or m.get("id")}


def read_roster(call, project, team=None):
    """{"team", "source", "members": [{"id", "name"}]}. team: a name or id; None is the project's default team."""
    tried = []
    s, its = call("GET", "work/teamsettings/iterations?$timeframe=current", team=team)
    current = (its or {}).get("value") or [] if s == 200 else []
    found = None
    if len(current) == 1:
        s, caps = call("GET", "work/teamsettings/iterations/%s/capacities" % current[0]["id"], team=team)
        if s == 200:
            rows = (caps or {}).get("teamMembers")
            rows = (caps or {}).get("value") or [] if rows is None else rows
            found = {"team": team, "source": "capacities",
                     "members": [_member(r.get("teamMember") or {}) for r in rows if r.get("teamMember")]}
            if found["members"]:
                return found
        tried.append("the sprint's capacities: HTTP %s%s" % (s, _refused(s, "work/teamsettings/iterations")))
    else:
        tried.append("no current sprint (HTTP %s)%s" % (s, _refused(s, "work/teamsettings/iterations")))
    ref = team
    if ref is None:
        s, info = call("GET", "projects/%s" % project, org_level=True)
        ref = ((info or {}).get("defaultTeam") or {}).get("id") if s == 200 else None
        project = (info or {}).get("id") or project if s == 200 else project
        if not ref:
            tried.append("the project's default team: HTTP %s%s" % (s, _refused(s, "projects")))
    if ref:
        s, body = call("GET", "projects/%s/teams/%s/members" % (project, ref), org_level=True)
        if s == 200:
            return {"team": team, "source": "members",
                    "members": [_member(m.get("identity") or {}) for m in (body or {}).get("value") or []]}
        tried.append("the team's members: HTTP %s%s" % (s, _refused(s, "projects")))
    if found is not None:
        return found
    raise Unread("; ".join(tried))


def on_roster(me, roster):
    names = {(m["name"] or "").casefold() for m in roster["members"]}
    return any(m["id"] == me["id"] for m in roster["members"]) or (me["name"] or "").casefold() in names


def kit_commit(kit=None, run=subprocess.run):
    """The short commit that last changed the kit (.factory), or None when git cannot say."""
    kit = kit or launcher.PLUGIN_ROOT
    try:
        out = run(["git", "-C", kit, "log", "-1", "--format=%h", "--", "."], capture_output=True, text=True, timeout=30)
    except (OSError, subprocess.SubprocessError):
        return None
    return (out.stdout or "").strip() or None if out.returncode == 0 else None


def line_text(pc, name, date, kit):
    return "%s — %s — ready — %s, kit %s" % (name, pc, date, kit)


def _text_lines(description):
    return [l.strip() for l in register.plain(description or "").split("\n") if l.strip()]


def parse_lines(description):
    out = []
    for l in _text_lines(description):
        m = LINE.match(l)
        if m:
            out.append(dict(m.groupdict(), line=l))
    return out


def _old_order(entry, name):
    """A line from before the ruling, «<pc> — <name>»: its second part is the person (and its first is not)."""
    return entry["pc"].casefold() == name.casefold() and entry["name"].casefold() != name.casefold()


def _swapped(entry):
    return dict(entry, pc=entry["name"], name=entry["pc"])


def mine(entries, pc, name, old_pcs=()):
    """This (person, PC)'s lines, read in the new order: the new form by its PC, the old form by this PC or its old names."""
    pcs = {p.casefold() for p in (pc,) + tuple(old_pcs) if p}
    out = []
    for e in entries:
        if _old_order(e, name):
            e = _swapped(e)
            if e["pc"].casefold() in pcs:
                out.append(e)
        elif e["name"].casefold() == name.casefold() and e["pc"].casefold() == pc.casefold():
            out.append(e)
    return out


def registry(boards, create=True):
    """The registry Task: the first «Team PCs» Task tagged factory-pcs; made when create and there is none."""
    for iid in boards.find("Task", REGISTRY_TITLE):
        item = boards.get(iid)
        tags = [t.strip().lower() for t in str(item["fields"].get("System.Tags") or "").split(";")]
        if REGISTRY_TAG in tags:
            return item
    if not create:
        return None
    return boards.create("Task", {"System.Title": REGISTRY_TITLE, "System.Tags": REGISTRY_TAG,
                                  "System.Description": register.as_html(REGISTRY_HEAD)})


def record(boards, pc, name, date, kit, old_pcs=()):
    """This (person, pc)'s line, replaced in place or added: "kept", "updated" or "added". The person's lines from before the
    ruling are rewritten in the new order; this PC's (by pc or one of old_pcs) is the one replaced. A conflict is read
    again once."""
    new = line_text(pc, name, date, kit)
    for attempt in (1, 2):
        item = registry(boards)
        lines, done, action, before = [], False, "added", _text_lines(item["fields"].get("System.Description"))
        for l in before:
            l = REGISTRY_HEAD if l == OLD_HEAD else l
            m = LINE.match(l)
            e = dict(m.groupdict(), line=l) if m else None
            if e and mine([e], pc, name, old_pcs):
                if done:
                    continue                                   # a duplicate left by hand: dropped
                if not _old_order(e, name) and (e["date"], e["kit"]) == (date, kit):
                    new = l                                    # the name's case aside, the same line
                l, done, action = new, True, "updated"
            elif e and _old_order(e, name):
                o = _swapped(e)                                # the person's other PC, written the old way
                l = line_text(o["pc"], o["name"], o["date"], o["kit"])
            lines.append(l)
        if not done:
            lines.append(new)
        if lines == before:
            return "kept"
        try:
            boards.update(item["id"], {"System.Description": register.as_html("\n".join(lines))}, expected_rev=item["rev"])
            return action
        except B.Conflict:
            if attempt == 2:
                raise


def team_table(roster, lines):
    """Each member with their PCs (oldest first) and last-ready date; the members with no PC; lines of no member."""
    names = {(m["name"] or "").casefold() for m in roster["members"]}
    lines = [_swapped(l) if l["pc"].casefold() in names and l["name"].casefold() not in names else l for l in lines]
    members, no_pc, matched = [], [], set()
    for m in sorted(roster["members"], key=lambda m: (m["name"] or "").casefold()):
        pcs = [l for l in lines if l["name"].casefold() == (m["name"] or "").casefold()]
        matched.update(id(l) for l in pcs)
        if pcs:
            members.append({"name": m["name"], "pcs": [{"pc": l["pc"], "ready": l["date"], "kit": l["kit"]} for l in pcs],
                            "last_ready": max(l["date"] for l in pcs)})
        else:
            no_pc.append(m["name"])
    return {"team": roster.get("team"), "source": roster.get("source"), "members": members, "no_pc": no_pc,
            "not_on_roster": [{"name": l["name"], "pc": l["pc"], "ready": l["date"]} for l in lines if id(l) not in matched]}


def main(as_json=False, call=None, boards=None, project=None, root=None):
    """factory team: read only."""
    if call is None:
        from . import azdo
        call, project = azdo.call, azdo.PROJECT
    boards = boards or B.open_boards()
    roster = read_roster(call, project, configured_team(root))
    item = registry(boards, create=False)
    t = team_table(roster, parse_lines(item["fields"].get("System.Description")) if item else [])
    if as_json:
        print(json.dumps(t, indent=1, ensure_ascii=False))
        return 0
    print("%s: %d member(s), read from %s" % (t["team"] or "the project's default team",
                                             len(t["members"]) + len(t["no_pc"]),
                                             "the sprint's capacities" if t["source"] == "capacities" else "the team's members"))
    for m in t["members"]:
        print("  %s — last ready %s — %s" % (m["name"], m["last_ready"], ", ".join(
            "%s (%s, kit %s)" % (p["pc"], p["ready"], p["kit"]) for p in m["pcs"])))
    print("No PC ready yet: %s" % (", ".join(t["no_pc"]) or "none"))
    if t["not_on_roster"]:
        print("PCs of people not on the roster: %s" % ", ".join("%s (%s)" % (l["pc"], l["name"]) for l in t["not_on_roster"]))
    if not item:
        print("The registry «%s» is not made yet: factory doctor makes it on the first PC with no FAIL." % REGISTRY_TITLE)
    return 0
