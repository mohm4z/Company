"""factory inbox: what waits for the caller, read only. Azure is the team's shared channel (a message between Claude sessions
reaches only the same PC), so each PC asks Azure for its own work.

The caller is the token's identity (connectionData). The lead is who «Project values: Lead» (.factory/PROJECT-VALUES.md) names, or the
required reviewer init set on the kit's branches (project_init.wanted_policies: the identity that ran init); anyone else
is a developer. Every entry ends with the next command, with no --pc: the PC is this computer's own name (identity.this_pc).
With --new, an entry already shown on this PC is not shown again: the seen list is <work>/<pc>/.factory/inbox-seen.json (the
work folder: identity.work_root), keyed by what makes the entry news (a new vote, a new note, a new push).

  developer  start     a task of theirs in the current sprint, New or Ready, waiting for nothing
             waits     the same, but a code, data or order dependency has not landed (cycle.unlanded): never startable
             returned  a task of theirs Active, not landed, whose latest note is someone else's (the lead sent it back)
             review    their open PR into an integration branch with open review comments or a reviewer's vote
  lead       merge     a PR into an integration branch waiting for review and factory merge (lead_prs_ready)
             sync      the PR from the first main branch into a sprint's branch, for factory sync-pr
             request   a User Story tagged «request» with no spec in its acceptance yet
             stale     an Active task of the current sprint, not landed, unchanged for --days days
No plan waits for the lead (the developer's own spec and argue open the code gate), so none is ever listed.
"""
import datetime
import json
import os
import re

from . import boards as B
from . import cycle, identity, launcher, scopes
from . import project_init as PI

STARTABLE = ("New", "Ready", "To Do")
OPEN = STARTABLE + ("Active",)
DEV_TYPES = ("Task", "Bug")
STALE_DAYS = 3
SEEN_FILE = "inbox-seen.json"
SEEN_KEEP = 2000
VOTES = {10: "approved", 5: "approved with suggestions", -5: "waiting for the author", -10: "rejected"}
ACCEPTANCE = "Microsoft.VSTS.Common.AcceptanceCriteria"
COMMENTS_API = "7.1-preview.4"


class Refused(Exception):
    """Nothing could be listed: the reason says what to fix."""


def azure_call():
    """The Azure client, loaded only when inbox runs: a PC with no token file is told so, not shown a traceback."""
    try:
        from . import azdo
    except Exception as e:                     # the token file is read when the client loads
        raise Refused("Azure cannot be reached from this PC (%s): factory doctor names the fix" % str(e)[:160])
    return azdo.call


# ---- who asks ----

def whoami(call):
    """The token's person (team.whoami, the one connectionData reader), refused when the token is."""
    from . import team
    try:
        return team.whoami(call)
    except team.Unread as e:
        raise Refused("who is signed in could not be read (%s)" % e)


def _names(text, me):
    return any(n and re.search(r"(?<!\w)%s(?!\w)" % re.escape(n), text, re.I) for n in (me["name"], me["mail"]))


def is_lead(call, root, me):
    """The Lead row (.factory/PROJECT-VALUES.md) names the caller, or the caller is the required reviewer init set (the identity that ran it)."""
    try:
        lead = PI.read_project_values(root).get("Lead", "")
    except OSError:
        lead = ""
    if _names(lead, me):
        return True
    s, b = call("GET", "policy/configurations")
    if s != 200:                               # a developer's token may not read policies: not the lead
        return False
    reviewers = PI.POLICY_TYPES["Required reviewers"]
    return any(p.get("isEnabled", True) and (p.get("type") or {}).get("id") == reviewers
               and me["id"] in ((p.get("settings") or {}).get("requiredReviewerIds") or []) for p in (b or {}).get("value") or [])


def _mine(field, me):
    """System.AssignedTo: an identity object from Azure, «Name <mail>» from the fake."""
    if isinstance(field, dict):
        return field.get("id") == me["id"] or (me["mail"] and (field.get("uniqueName") or "").lower() == me["mail"].lower())
    return bool(field) and _names(str(field), me)


def _person(field):
    if isinstance(field, dict):
        return field.get("displayName") or field.get("uniqueName") or "?"
    return re.sub(r"\s*<[^>]*>\s*$", "", str(field or "")) or "nobody"


# ---- Azure reads ----

class _Sprint:
    """The boards with the current iteration read once (cycle reads it per item otherwise)."""

    def __init__(self, boards):
        self.boards, self.current = boards, boards.current_iteration()

    def current_iteration(self):
        return self.current

    def __getattr__(self, name):
        return getattr(self.boards, name)


def _refused(status, path):
    """For a 401/403, what the token lacks: the scope this call needs from the one list, and the fix; else ""."""
    said = scopes.refusal(status, path)
    return ": " + said if said else ""


def _wiql(call, types, where=""):
    q = ("SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] IN (%s) "
         "AND [System.State] IN (%s)%s ORDER BY [Microsoft.VSTS.Common.Priority], [System.Id]"
         % (", ".join("'%s'" % t for t in types), ", ".join("'%s'" % s for s in OPEN), where))
    s, b = call("POST", "wit/wiql", body={"query": q}, timeout=B.READ_TIMEOUT)
    if s != 200:
        raise Refused("the work items could not be read (HTTP %s %s)%s"
                      % (s, str((b or {}).get("message", ""))[:120], _refused(s, "wit/wiql")))
    return [w["id"] for w in (b or {}).get("workItems") or []]


def _sprint_items(call, sb, types, extra=""):
    where = extra
    if sb.current:
        where += " AND [System.IterationPath] UNDER '%s'" % sb.current.replace("'", "''")
    return [i for i in (sb.get(n) for n in _wiql(call, types, where)) if cycle.in_current_sprint(sb, i) is None]


def _active_prs(call, creator=None):
    path = "git/pullrequests?searchCriteria.status=active&$top=200"
    if creator:
        path += "&searchCriteria.creatorId=" + creator
    s, b = call("GET", path)
    if s != 200:
        raise Refused("the pull requests could not be read (HTTP %s)%s" % (s, _refused(s, "git/pullrequests")))
    return (b or {}).get("value") or []


def _branches(root):
    try:
        config, targets, pattern = PI.load_config(root)
    except (OSError, ValueError) as e:
        raise Refused("factory.json not read (%s)" % str(e)[:120])
    if not pattern:
        raise Refused("factory.json names no branches.integration")
    ref, match = PI.integration_scope(pattern)
    into = (lambda t: t.startswith(ref)) if match == "Prefix" else (lambda t: t == ref)
    return into, ["refs/heads/" + t for t in targets or ["main"]], pattern


def _sprint_of(target, pattern):
    """«02» from refs/heads/sprint/02 when the pattern is sprint/{sprint}."""
    head, _, tail = pattern.partition("{sprint}")
    name = target[len("refs/heads/"):]
    if name.startswith(head) and name.endswith(tail):
        return name[len(head):len(name) - len(tail) if tail else None]
    return name


def lead_prs_ready(call, me_id, root, prs=None):
    """The hook point for the lead's automation: the open, non-draft pull requests into an integration branch that are not the
    sync from a main branch and that the lead has not sent back (his vote is not negative). Read only: merging stays factory
    merge's, on the lead's word."""
    into, mains, _ = _branches(root)
    out = []
    for p in _active_prs(call) if prs is None else prs:
        if p.get("isDraft") or not into(p.get("targetRefName", "")) or p.get("sourceRefName") in mains:
            continue
        if any(r.get("id") == me_id and (r.get("vote") or 0) < 0 for r in p.get("reviewers") or []):
            continue
        out.append(p)
    return out


def _head(p):
    return (p.get("lastMergeSourceCommit") or {}).get("commitId") or ""


def entry(kind, item_id, title, why, next_cmd, news):
    """news: what makes this entry new; a change to it shows the entry again under --new."""
    return {"kind": kind, "id": int(item_id), "title": str(title or ""), "why": why, "next": next_cmd,
            "_key": "%s|%s|%s" % (kind, item_id, news)}


# ---- the developer ----

def _latest_note(call, item_id):
    s, b = call("GET", "wit/workItems/%d/comments?$top=1&order=desc" % int(item_id), version=COMMENTS_API)
    comments = (b or {}).get("comments") or [] if s == 200 else []
    return comments[0] if comments else None


def _review(call, p, me):
    rid, n = p["repository"]["id"], p["pullRequestId"]
    s, b = call("GET", "git/repositories/%s/pullRequests/%d/threads" % (rid, n))
    open_threads = []
    for t in (b or {}).get("value") or [] if s == 200 else []:
        if t.get("isDeleted") or t.get("status") not in ("active", "pending"):
            continue
        theirs = [c for c in t.get("comments") or [] if c.get("commentType", "text") == "text" and not c.get("isDeleted")
                  and (c.get("author") or {}).get("id") != me["id"]]
        if theirs:
            open_threads.append((t["id"], max(c.get("id", 0) for c in theirs)))
    votes = sorted(((r.get("displayName") or "?"), r.get("vote") or 0) for r in p.get("reviewers") or []
                   if r.get("id") != me["id"] and (r.get("vote") or 0))
    if not open_threads and not votes:
        return None
    parts = []
    if open_threads:
        parts.append("%d open review comment%s" % (len(open_threads), "" if len(open_threads) == 1 else "s"))
    if votes:
        parts.append("votes: " + ", ".join("%s: %s" % (who, VOTES.get(v, v)) for who, v in votes))
    s, w = call("GET", "git/repositories/%s/pullRequests/%d/workitems" % (rid, n))
    tasks = [int(x["id"]) for x in (w or {}).get("value") or []] if s == 200 else []
    if open_threads or any(v < 0 for _, v in votes):
        nxt = ("factory resume %d" % tasks[0]) if tasks else "factory inbox"
    else:
        parts.append("approved: the lead merges it")
        nxt = "factory inbox"
    return entry("review", n, p.get("title"), "; ".join(parts), nxt, json.dumps([open_threads, votes]))


def developer(boards, call, root, me, repo):
    into, _, _ = _branches(root)
    sb = _Sprint(boards)
    found = {k: [] for k in ("start", "returned", "review", "waits")}
    for item in _sprint_items(call, sb, DEV_TYPES, " AND [System.AssignedTo] = @me"):
        f = item["fields"]
        if not _mine(f.get("System.AssignedTo"), me):
            continue
        state, title = f.get("System.State"), f.get("System.Title")
        if state in STARTABLE:
            waits = cycle.unlanded(sb, item)
            if waits:
                found["waits"].append(entry("waits", item["id"], title, "waits for " + ", ".join(waits),
                                            "factory inbox", ",".join(waits)))
            else:
                found["start"].append(entry("start", item["id"], title, "%s, in %s, waits for nothing" % (state, sb.current or "the sprint"),
                                            "factory start %d --repo %s" % (item["id"], repo or "<clone>"), state))
        elif state == "Active" and not (f.get(cycle.FIELD_LANDED) or "").strip():
            note = _latest_note(call, item["id"])
            if note and (note.get("createdBy") or {}).get("id") != me["id"]:
                text = " ".join(cycle._plain(note.get("text")).split())
                found["returned"].append(entry("returned", item["id"], title, "Active with a new note from %s: %s"
                                               % (_person(note.get("createdBy")), text[:120]),
                                               "factory resume %d" % item["id"], note.get("id")))
    for p in _active_prs(call, creator=me["id"]):
        if into(p.get("targetRefName", "")):
            e = _review(call, p, me)
            if e:
                found["review"].append(e)
    return found["start"] + found["returned"] + found["review"] + found["waits"]


# ---- the lead ----

def _age_days(changed, now):
    m = re.match(r"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)", str(changed or ""))
    if not m:
        return None
    return (now - datetime.datetime.strptime(m.group(1), "%Y-%m-%dT%H:%M:%S")).days


def lead(boards, call, root, me, days, now):
    into, mains, pattern = _branches(root)
    prs = _active_prs(call)
    out = []
    for p in lead_prs_ready(call, me["id"], root, prs):
        why = "by %s into %s" % ((p.get("createdBy") or {}).get("displayName", "?"), p["targetRefName"][len("refs/heads/"):])
        if p.get("mergeStatus") == "conflicts":
            why += "; conflicts: the developer merges the sprint's branch in first"
        out.append(entry("merge", p["pullRequestId"], p.get("title"), why, "factory merge %d" % p["pullRequestId"], _head(p)))
    for p in prs:
        if p.get("sourceRefName") in mains and into(p.get("targetRefName", "")) and not p.get("isDraft"):
            why = "%s into %s" % (p["sourceRefName"][len("refs/heads/"):], p["targetRefName"][len("refs/heads/"):])
            if p.get("mergeStatus") == "conflicts":
                why += "; conflicts: factory sync-pr names the steps"
            out.append(entry("sync", p["pullRequestId"], p.get("title"), why,
                             "factory sync-pr %s" % _sprint_of(p["targetRefName"], pattern), _head(p)))
    for n in _wiql(call, ("User Story",), " AND [System.Tags] CONTAINS '%s'" % cycle.REQUEST_TAG):
        item = boards.get(n)
        f = item["fields"]
        tags = [t.strip().lower() for t in str(f.get("System.Tags") or "").split(";")]
        if cycle.REQUEST_TAG in tags and not cycle._plain(f.get(ACCEPTANCE)):
            out.append(entry("request", n, f.get("System.Title"), "a request with no spec yet (the lead-intake skill)",
                             'factory request <request file> --title "%s" --spec <SPEC.md>' % f.get("System.Title"), "new"))
    sb = _Sprint(boards)
    for item in _sprint_items(call, sb, DEV_TYPES):
        f = item["fields"]
        if f.get("System.State") != "Active" or (f.get(cycle.FIELD_LANDED) or "").strip():
            continue
        age = _age_days(f.get("System.ChangedDate"), now)
        if age is not None and age >= days:
            out.append(entry("stale", item["id"], f.get("System.Title"), "Active, no change for %d days (%s)"
                             % (age, _person(f.get("System.AssignedTo"))), "factory show %d" % item["id"],
                             f.get("System.ChangedDate")))
    return out


# ---- the seen list ----

def seen_path(pcs_root, pc):
    return os.path.join(launcher.pc_dir(pcs_root, pc), SEEN_FILE)


def only_new(items, path):
    """The entries not shown before on this PC; they are marked shown. A changed entry has a new key, so it shows again once."""
    try:
        with open(path, encoding="utf-8") as f:
            seen = json.load(f).get("seen") or []
    except (OSError, ValueError, AttributeError):
        seen = []
    known = set(seen)
    fresh = [e for e in items if e["_key"] not in known]
    if fresh:
        seen = (seen + [e["_key"] for e in fresh])[-SEEN_KEEP:]
        os.makedirs(os.path.dirname(path), exist_ok=True)
        tmp = path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump({"seen": seen}, f, ensure_ascii=False)
        os.replace(tmp, path)
    return fresh


# ---- one run ----

def collect(boards, call, root, pc=None, pcs_root=None, repo=None, new=False, role=None, days=STALE_DAYS, now=None):
    me = whoami(call)
    role = role or ("lead" if is_lead(call, root, me) else "developer")
    if role == "lead":
        items = lead(boards, call, root, me, days, now or datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None))
    else:
        items = developer(boards, call, root, me, repo)
    if new:
        items = only_new(items, seen_path(pcs_root or identity.work_root(), pc or identity.this_pc()))
    return {"role": role, "who": me["name"], "items": items}


def to_json(out):
    return json.dumps([{k: e[k] for k in ("kind", "id", "title", "why", "next")} for e in out["items"]], ensure_ascii=False, indent=1)


def render(out):
    head = "%s, as %s:" % (out["who"] or "you", "the lead" if out["role"] == "lead" else "a developer")
    if not out["items"]:
        return head + " nothing waits for you."
    lines = [head]
    for e in out["items"]:
        lines.append("%-8s %-6s %s — %s → %s" % (e["kind"], e["id"], e["title"][:60], e["why"], e["next"]))
    return "\n".join(lines)
