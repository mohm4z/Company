"""factory review-pr: the lead's AI reviews one task pull request (a task branch into the integration branch) and merges it,
returns it or escalates it, on the lead's PC, with the lead's token and no click from the lead. The release pull request (the
integration branch into a main branch) is never this command's: it stays the lead's own approval.

Two calls per pull request, so the lead's agent works between them (.claude/skills/lead-merge/SKILL.md):

prepare (`factory review-pr <pr>`): the PR, its one linked task's acceptance and its story's acceptance; a worktree of the
lead's clone at the PR's head; the Codex hunt over the PR's diff (review.hunt_pr, the same call as a task's hunt); the
escalation checks. It writes packet.json in <work>/<lead's pc>/.factory/reviews/<pr>/ and changes nothing in Azure.

apply (`factory review-pr <pr> --apply`): reads findings.json, the agent's verdict (its review of the acceptance against the
diff and of each addition beyond the task, and the refute pass over its own and Codex's findings), then, in this order:
- escalate (notify, never decide): a change beyond the task that touches schema, API contract, permissions or exposure; a
  protected path; a conflict between tasks (another open PR into the same branch changes the same file, or the merge
  conflicts); a reviewer disagreement left after the argue rounds. The PR is left open with a comment saying why.
- return: any confirmed finding, never merged: one PR comment per finding, then the outcome the findings file names (back to
  the developer: activate and note; or a Bug or a Task assigned to the developer and linked to the PR).
- hold: the hunt did not answer, the PR's own facts, or CHECK on its head is red: left open with a comment saying why.
- merge: the same path as `factory merge` (CHECK again on the head in a fresh worktree, the lead's vote, a squash of exactly
  that head, the tasks marked landed), after a comment saying it was the lead's AI.
Each outcome is one line of <work>/<lead's pc>/.factory/review-log.jsonl (the work folder: identity.work_root); `factory review-pr --summary` prints them.
"""
import datetime
import json
import os
import re
import shutil
import subprocess
import sys
import types

from . import boards as B
from . import cycle, gitutil, register, review
from . import gatekeeper as G
from . import paths as P
from .policy import PROTECTED

LOG = "review-log.jsonl"
PACKET = "packet.json"
FINDINGS = "findings.json"
APPROVED = "approved by the lead's AI: review + Codex + CHECK on tree %s"
ARGUE_ROUNDS = 2                   # Project values: Round and time limits; factory.json "review": {"argue_rounds": n}
VERDICTS = ("confirmed", "refuted", "disputed")
SOURCES = ("claude", "codex")
OUTCOMES = ("back", "bug", "task")
# A change beyond the task that touches one of these goes to the lead. factory.json "review": {"escalate": {kind: [globs]}}
# replaces a kind's list; "schema" also takes data.migrations and data.model_globs.
ESCALATE = {
    "schema": ["**/Migrations/**", "**/*.sql"],
    "contract": ["contracts/**", "**/openapi*.json", "**/openapi*.yaml", "**/*.openapi.json", "**/*.openapi.yaml",
                 "**/swagger*.json"],
    "permissions": ["**/Permissions/**", "**/*Permission*.cs", "**/*Permission*.json", "**/Authorization/**",
                    "**/*Policies.cs"],
    "exposure": ["**/appsettings*.json", "**/launchSettings.json", "**/Settings/**", "**/*Cors*"],
}
PERMISSION_LINE = re.compile(r"\[\s*(Authorize|AllowAnonymous)\b|\.RequireAuthorization\s*\(|\.AllowAnonymous\s*\(")


class Refused(G.Refused):
    pass


def _now():
    return datetime.datetime.now().strftime("%Y-%m-%dT%H:%M:%S")


class Api(G.AzureApi):
    """The merge's calls, and the review's own: a comment thread, the open PRs into a branch, a PR's changed files. A test
    gives its own call(method, path, ...) in place of the factory's client."""

    def __init__(self, call=None):
        if call is None:
            super().__init__()
        else:
            self.az = types.SimpleNamespace(call=call)

    def comment(self, repo, pr_id, text, path=None, line=None):
        register._scan(text, "the comment")
        body = {"comments": [{"parentCommentId": 0, "content": text, "commentType": 1}], "status": 1}
        if path:
            ctx = {"filePath": "/" + path.lstrip("/")}
            if line:
                ctx.update(rightFileStart={"line": int(line), "offset": 1}, rightFileEnd={"line": int(line), "offset": 1})
            body["threadContext"] = ctx
        return self._call("commenting on PR %d" % pr_id, "POST", "git/repositories/%s/pullRequests/%d/threads" % (repo, pr_id), body)

    def active_prs(self, repo, target):
        return self._call("listing the open PRs into %s" % target, "GET", "git/repositories/%s/pullrequests?"
                          "searchCriteria.status=active&searchCriteria.targetRefName=%s&$top=200" % (repo, target))["value"]

    def pr_files(self, repo, pr_id):
        last = max(self.iterations(repo, pr_id), key=lambda i: i["id"])["id"]
        data = self._call("reading PR %d's files" % pr_id, "GET", "git/repositories/%s/pullRequests/%d/iterations/%d/changes"
                          "?$top=2000&$compareTo=0" % (repo, pr_id, last))
        return sorted({e["item"]["path"].lstrip("/") for e in data.get("changeEntries") or []
                       if (e.get("item") or {}).get("path") and not e["item"].get("isFolder")})


class LocalClone:
    """The lead's own clone at root: the PR's head in a worktree of the review's folder, kept between prepare and apply."""

    def __init__(self, root):
        self.root = root

    def open(self, pr, head, folder):
        source, target = pr["sourceRefName"], pr["targetRefName"]
        tips = dict((ref, sha) for sha, ref in (l.split("\t") for l in
                                                 G._git(self.root, "ls-remote", "origin", source, target).splitlines()))
        if tips.get(source) != head:
            raise Refused("origin's %s is %s, the PR's head %s: wait for the push to settle"
                          % (source, (tips.get(source) or "absent")[:12], head[:12]))
        if target not in tips:
            raise Refused("origin has no %s" % target)
        G._git(self.root, "fetch", "-q", "origin", source, target)
        tip = tips[target]
        base = G._git(self.root, "merge-base", tip, head)
        conflicts = G.probe(self.root, tip, head)
        wt = os.path.join(folder, "wt")
        if os.path.isdir(wt):
            at = subprocess.run(["git", "-C", wt, "rev-parse", "HEAD"], capture_output=True, text=True).stdout.strip()
            if at == head:
                return {"worktree": wt, "base": base, "conflicts": conflicts}
            self.close(folder)
        G._git(self.root, "worktree", "add", "-q", "--detach", wt, head)
        return {"worktree": wt, "base": base, "conflicts": conflicts}

    def close(self, folder):
        wt = os.path.join(folder, "wt")
        subprocess.run(["git", "worktree", "remove", "--force", wt], cwd=self.root, capture_output=True)
        shutil.rmtree(wt, ignore_errors=True)


# ---- what the PR is ----

def check_task_pr(pr, config):
    """A task PR goes into the integration branch; the release PR, into a main branch, is the lead's own."""
    pr_id = pr["pullRequestId"]
    target = pr.get("targetRefName", "").split("refs/heads/", 1)[-1]
    if target in ((config.get("release") or {}).get("targets") or ["main"]):
        raise Refused("PR %d goes into %s, a main branch: the release pull request is the lead's own approval, never "
                      "review-pr's" % (pr_id, target))
    pattern = ((config.get("branches") or {}).get("integration") or "").split("refs/heads/", 1)[-1]
    if not pattern:
        raise Refused("factory.json names no branches.integration: a task PR's target cannot be told")
    rx = "^" + re.escape(pattern).replace(re.escape("{sprint}"), r"\d+") + "$"
    if not re.match(rx, target):
        raise Refused("PR %d goes into %s, not the integration branch (%s): not a task pull request" % (pr_id, target, pattern))


def _context(api, boards, pr_id, config):
    pr = api.pr(pr_id)
    if pr.get("status") != "active":
        raise Refused("PR %d is %s, not active" % (pr_id, pr.get("status")))
    check_task_pr(pr, config)
    repo = pr["repository"]["id"]
    linked = sorted(api.pr_work_items(repo, pr_id))
    if len(linked) != 1:
        raise Refused("PR %d is linked to %s; a task's PR is linked to its one item" % (pr_id, linked or "no item"))
    item = boards.get(linked[0])
    story_id = register.parent_of(item)
    return {"pr": pr, "repo": repo, "head": pr["lastMergeSourceCommit"]["commitId"], "item": item,
            "story": boards.get(story_id) if story_id else None}


def _item_paths(item):
    return [p.strip() for p in str(item["fields"].get(B.FIELD_PATHS) or "").splitlines() if p.strip()]


def _spec_text(ctx):
    """What the hunt reads in place of a spec: the task's and the story's acceptance, and the developer's report."""
    parts = []
    for label, it in (("TASK", ctx["item"]), ("STORY", ctx["story"])):
        if it:
            f = it["fields"]
            parts.append("%s AB#%d %s\nAcceptance:\n%s" % (label, it["id"], f.get("System.Title", ""),
                                                             register.plain(f.get(register.FIELD_ACCEPTANCE)) or "(none)"))
    parts.append("THE DEVELOPER'S REPORT\n%s" % (ctx["pr"].get("description") or "(none)"))
    return "\n\n".join(parts)


def changes(worktree, base):
    """The files the PR changes against base, and each file's added and removed lines."""
    files = gitutil.changed_files(worktree, base)
    out = subprocess.run(["git", "-c", "core.quotepath=off", "-C", worktree, "diff", "-U0", "--no-color", "--no-prefix",
                          "--no-renames", base, "--"], capture_output=True, text=True, encoding="utf-8", errors="replace").stdout
    lines, minus, current = {}, None, None
    for l in out.splitlines():
        if l.startswith("--- "):
            minus = l[4:]
        elif l.startswith("+++ "):
            current = minus if l[4:] == "/dev/null" else l[4:]
        elif current and l[:1] in "+-" and l:
            lines.setdefault(current, []).append(l[1:])
    return files, lines


def _globs(config):
    out = {k: list(v) for k, v in ESCALATE.items()}
    data = config.get("data") or {}
    out["schema"] += [g for g in [data.get("migrations")] + list(data.get("model_globs") or []) if g]
    for kind, globs in ((config.get("review") or {}).get("escalate") or {}).items():
        out[kind] = list(globs)
    return out


def _rounds(config):
    return int((config.get("review") or {}).get("argue_rounds") or ARGUE_ROUNDS)


def _others(api, ctx):
    me = ctx["pr"]["pullRequestId"]
    return [(p["pullRequestId"], api.pr_files(ctx["repo"], p["pullRequestId"]))
            for p in api.active_prs(ctx["repo"], ctx["pr"]["targetRefName"]) if p["pullRequestId"] != me]


def escalations(ctx, files, lines, additions, config, others, conflicts, findings):
    """Every reason the lead decides this PR, each a line naming its kind first; empty when the lead's AI may."""
    reasons = []
    own = _item_paths(ctx["item"])
    beyond = sorted({f for f in files if not own or not P.matches(f, own)} |
                    {p for a in additions or [] for p in a.get("paths") or []})
    globs = _globs(config)
    for kind in ("schema", "contract", "permissions", "exposure"):
        hit = [f for f in beyond if P.matches(f, globs.get(kind) or [])
               or (kind == "permissions" and any(PERMISSION_LINE.search(l) for l in lines.get(f, [])))]
        if hit:
            reasons.append("%s: a change beyond the task touches %s" % (kind, ", ".join(hit[:5])))
    prot = [f for f in files if P.matches(f, PROTECTED) and not P.matches(f, [".verify/**"]) and not (own and P.matches(f, own))]
    if prot:
        reasons.append("protected: %s" % ", ".join(prot[:5]))
    for other, their in others:
        both = sorted(set(files) & set(their))
        if both:
            reasons.append("conflict between tasks: PR %d changes %s too" % (other, ", ".join(both[:5])))
    if conflicts:
        reasons.append("conflict: the PR does not merge cleanly into %s on %s"
                       % (ctx["pr"]["targetRefName"].split("refs/heads/", 1)[-1], ", ".join(conflicts[:5])))
    limit = _rounds(config)
    for f in findings or []:
        if f.get("verdict") == "disputed" and int(f.get("rounds") or 0) >= limit:
            reasons.append("disagree: the reviewers still disagree on «%s» after %d argue rounds" % (f.get("title"), f["rounds"]))
    return reasons


# ---- the findings file the lead's agent writes ----

def check_findings(doc, pr_id, head):
    if not isinstance(doc, dict) or doc.get("artifact_type") != "pr-review":
        raise Refused("%s is not a pr-review artifact" % FINDINGS)
    if doc.get("pr") != pr_id:
        raise Refused("%s is for PR %s, not %d" % (FINDINGS, doc.get("pr"), pr_id))
    if doc.get("head") != head:
        raise Refused("%s reviewed %s; PR %d's head is now %s: review it again"
                      % (FINDINGS, str(doc.get("head"))[:12], pr_id, head[:12]))
    problems = []
    if doc.get("acceptance") != "checked":
        problems.append('"acceptance": "checked" once every acceptance criterion is compared with the diff')
    if doc.get("refute") != "done":
        problems.append('"refute": "done" once every finding has its verdict')
    findings = doc.get("findings")
    if not isinstance(findings, list):
        problems.append('"findings" is a list')
        findings = []
    for n, f in enumerate(findings, 1):
        if not isinstance(f, dict):
            problems.append("finding %d is not an object" % n)
            continue
        for key in ("title", "file", "what", "fix"):
            if not isinstance(f.get(key), str) or not f[key].strip():
                problems.append("finding %d has no %s" % (n, key))
        if f.get("verdict") not in VERDICTS:
            problems.append("finding %d: verdict is one of %s" % (n, ", ".join(VERDICTS)))
        if f.get("source") not in SOURCES:
            problems.append("finding %d: source is one of %s" % (n, ", ".join(SOURCES)))
        if not isinstance(f.get("rounds"), int) or f["rounds"] < 0:
            problems.append("finding %d: rounds is the number of argue rounds held on it" % n)
        if f.get("verdict") == "refuted" and not (f.get("why") or "").strip():
            problems.append("finding %d is refuted with no why" % n)
    confirmed = [f for f in findings if isinstance(f, dict) and f.get("verdict") == "confirmed"]
    if confirmed and doc.get("outcome") not in OUTCOMES:
        problems.append('a confirmed finding needs "outcome": one of %s' % ", ".join(OUTCOMES))
    if doc.get("outcome") == "bug":
        for f in confirmed:
            if f.get("severity") not in register.SEVERITIES:
                problems.append("«%s» needs a severity for its Bug (%s)" % (f.get("title"), ", ".join(register.SEVERITIES)))
    adds = doc.get("additions", [])
    if not isinstance(adds, list) or any(not isinstance(a, dict) or not isinstance(a.get("paths", []), list) for a in adds):
        problems.append('"additions" is a list of {"what", "paths": [...]}')
    if problems:
        raise Refused("%s: %s" % (FINDINGS, "; ".join(problems)))
    return confirmed


def _read(path, missing):
    if not os.path.isfile(path):
        raise Refused(missing)
    with open(path, encoding="utf-8") as f:
        try:
            return json.load(f)
        except ValueError as e:
            raise Refused("%s is not JSON: %s" % (path, e))


def _write(path, obj):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(obj, f, indent=1, ensure_ascii=False)


# ---- the log ----

def _entries(log_path):
    if not os.path.isfile(log_path):
        return []
    out = []
    with open(log_path, encoding="utf-8") as f:
        for line in f:
            try:
                out.append(json.loads(line))
            except ValueError:
                continue                      # a cut last line is skipped, never fatal
    return out


def _log(log_path, now, ctx, status, why, **extra):
    entry = {"at": now(), "pr": ctx["pr"]["pullRequestId"], "item": ctx["item"]["id"], "head": ctx["head"], "status": status,
             "why": why}
    os.makedirs(os.path.dirname(log_path), exist_ok=True)
    with open(log_path, "a", encoding="utf-8") as f:
        f.write(json.dumps(entry, ensure_ascii=False) + "\n")
    return dict(entry, **extra)


def summary(log_path, since=None):
    """One line per outcome since the date (today by default): when, what, the PR and its task, and why."""
    since = since or _now()[:10]
    return ["%s %s %s PR %d AB#%d — %s" % (e["at"][:10], e["at"][11:16], e["status"], e["pr"], e["item"], e["why"])
            for e in _entries(log_path) if str(e.get("at", ""))[:10] >= since]


# ---- the two calls ----

def prepare(api, boards, pr_id, folder, config, clone, codex=None, runner=subprocess.run):
    ctx = _context(api, boards, pr_id, config)
    os.makedirs(folder, exist_ok=True)
    side = clone.open(ctx["pr"], ctx["head"], folder)
    files, lines = changes(side["worktree"], side["base"])
    status, seat = review.hunt_pr(side["worktree"], side["base"], _spec_text(ctx), folder, config.get("reviewer") or {},
                                  codex=codex, runner=runner)
    item, story = ctx["item"], ctx["story"]
    packet = {"artifact_type": "pr-review-packet", "schema_version": 1, "pr": pr_id, "head": ctx["head"], "base": side["base"],
              "worktree": side["worktree"], "files": files, "hunt": status, "seat": seat,
              "hunt_answer": os.path.join(folder, review.ANSWERS["hunt"]) if status == "answered" else None,
              "task": {"id": item["id"], "title": item["fields"].get("System.Title"), "paths": _item_paths(item),
                       "acceptance": register.plain(item["fields"].get(register.FIELD_ACCEPTANCE))},
              "story": {"id": story["id"], "title": story["fields"].get("System.Title"),
                        "acceptance": register.plain(story["fields"].get(register.FIELD_ACCEPTANCE))} if story else None,
              "escalations": escalations(ctx, files, lines, [], config, _others(api, ctx), side["conflicts"], []),
              "findings_file": os.path.join(folder, FINDINGS)}
    _write(os.path.join(folder, PACKET), packet)
    return packet


def _assignee(item):
    who = item["fields"].get("System.AssignedTo")
    if isinstance(who, dict):
        return who.get("uniqueName") or who.get("displayName")
    return who


def _return(api, boards, ctx, folder, confirmed, outcome):
    pr_id, repo, item = ctx["pr"]["pullRequestId"], ctx["repo"], ctx["item"]
    for f in confirmed:
        api.comment(repo, pr_id, "Finding (the lead's AI review, %s): %s\n%s\nFix: %s" % (f["source"], f["title"], f["what"], f["fix"]),
                    path=f["file"], line=f.get("line"))
    listed = "\n".join("- %s:%s — %s — fix: %s" % (f["file"], f.get("line", "?"), f["what"], f["fix"]) for f in confirmed)
    if outcome == "back":
        note = os.path.join(folder, "return-note.txt")
        with open(note, "w", encoding="utf-8") as fh:
            fh.write("Returned by the lead's AI from pull request %d. Fix these, then run factory finish again:\n%s\n"
                     % (pr_id, listed))
        register.activate(boards, item["id"])
        register.note(boards, item["id"], note)
        return "back to the developer"
    rows = []
    for f in confirmed:
        row = {"type": "Bug" if outcome == "bug" else "Task", "title": "%s (PR %d)" % (f["title"], pr_id),
               "description": "%s:%s — %s\nFix: %s" % (f["file"], f.get("line", "?"), f["what"], f["fix"]),
               "assigned": _assignee(item), "pr": pr_id, "iteration": item["fields"].get("System.IterationPath") or "current"}
        if ctx["story"]:
            row["parent"] = ctx["story"]["id"]
        if outcome == "bug":
            row.update(tags="finding", severity=f["severity"])
        rows.append({k: v for k, v in row.items() if v is not None})
    path = os.path.join(folder, "rows.json")
    _write(path, rows)
    made = register.add(boards, path)["rows"]
    return "%s %s" % ("Bug" if outcome == "bug" else "Task", ", ".join(str(r.get("created") or r.get("kept")) for r in made))


def apply(api, boards, pr_id, folder, config, clone, recheck, log_path, now=_now):
    ctx = _context(api, boards, pr_id, config)
    head, repo = ctx["head"], ctx["repo"]
    packet = _read(os.path.join(folder, PACKET), "no review of PR %d yet: run factory review-pr %d first" % (pr_id, pr_id))
    if packet.get("head") != head:
        raise Refused("PR %d moved to %s after its review: run factory review-pr %d again" % (pr_id, head[:12], pr_id))
    doc = _read(os.path.join(folder, FINDINGS), "no %s for PR %d: the lead's agent writes its verdict first" % (FINDINGS, pr_id))
    confirmed = check_findings(doc, pr_id, head)
    earlier = [e for e in _entries(log_path) if e.get("pr") == pr_id and e.get("head") == head]
    if earlier and earlier[-1]["status"] in ("returned", "escalated"):
        return dict(earlier[-1], again=True)
    limit = _rounds(config)
    open_ = [f for f in doc["findings"] if f["verdict"] == "disputed" and f["rounds"] < limit]
    if open_:
        raise Refused("argue again: «%s» is disputed after %d of %d argue rounds" % (open_[0]["title"], open_[0]["rounds"], limit))
    side = clone.open(ctx["pr"], head, folder)
    files, lines = changes(side["worktree"], side["base"])
    esc = escalations(ctx, files, lines, doc.get("additions") or [], config, _others(api, ctx), side["conflicts"], doc["findings"])

    def hold(why):
        if not (earlier and earlier[-1]["status"] == "held" and earlier[-1]["why"] == why):
            api.comment(repo, pr_id, "not merged by the lead's AI: %s" % why)
        return _log(log_path, now, ctx, "held", why)

    if esc:
        text = "escalated to the lead (left open; the lead decides): " + "; ".join(esc)
        if confirmed:
            text += "; and %d confirmed finding(s): %s" % (len(confirmed), "; ".join(f["title"] for f in confirmed))
        api.comment(repo, pr_id, text)
        return _log(log_path, now, ctx, "escalated", "; ".join(esc), escalations=esc)
    if confirmed:
        done = _return(api, boards, ctx, folder, confirmed, doc["outcome"])
        clone.close(folder)
        return _log(log_path, now, ctx, "returned", "%d confirmed finding(s): %s; %s" % (
            len(confirmed), "; ".join(f["title"] for f in confirmed), done))
    if packet.get("hunt") != "answered":
        return hold("the Codex hunt did not answer (%s): run factory review-pr %d again" % (packet.get("hunt"), pr_id))
    reasons = G.check_pr(api, ctx["pr"], repo)
    if reasons:
        return hold("; ".join(reasons))
    ev = recheck(ctx["pr"], head)
    reasons = G.check_evidence(api, repo, head, ev)
    if reasons:
        return hold("; ".join(reasons))
    api.comment(repo, pr_id, APPROVED % ev["tree"])
    result = cycle.merge(api, boards, pr_id, recheck=lambda pr, h: ev)
    clone.close(folder)
    return _log(log_path, now, ctx, "merged", "review + Codex + CHECK on tree %s" % ev["tree"][:12],
                merge=result.get("merge"), landed=result.get("landed"))


def cli(a, pcs_root):
    """The command line's review-pr: prepare, --apply or --summary, on the lead's PC (a.pc: this PC unless --pc overrides)."""
    from . import launcher
    try:
        sys.stdout.reconfigure(errors="replace")
    except (AttributeError, ValueError):
        pass
    lead = launcher.pc_dir(pcs_root, a.pc)
    log_path = os.path.join(lead, LOG)
    if a.summary:
        lines = summary(log_path, a.since)
        print("\n".join(lines) if lines else "nothing reviewed since %s" % (a.since or _now()[:10]))
        return 0
    if a.pr is None:
        print("give the pull request's number, or --summary", file=sys.stderr)
        return 2
    folder = os.path.join(lead, "reviews", str(a.pr))
    try:
        config = launcher._config(launcher.PROJECT_ROOT)
        api, boards, clone = Api(), B.open_boards(a.boards), LocalClone(launcher.PROJECT_ROOT)
        if a.apply:
            out = apply(api, boards, a.pr, folder, config, clone,
                        lambda pr, head: G.recheck_locally(launcher.PROJECT_ROOT, pr, head), log_path)
        else:
            out = prepare(api, boards, a.pr, folder, config, clone)
    except (G.Refused, cycle.Refused, register.Refused, launcher.LaunchRefused, B.Conflict, B.Unreadable) as e:
        print("refused: %s" % e, file=sys.stderr)
        return 3
    print(json.dumps(out, indent=1, ensure_ascii=False))
    return 0
