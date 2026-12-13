"""The lead-only cycle in four commands, each chaining the factory's existing steps.

  request  the lead files a hand-written request as it came (not reviewed), then again with the clarified SPEC.md: the parent
           item the split is published under
  start    a developer claims a task and prepares its worktree and binding; refused while a task it depends on (code, data, order)
           has not landed. The session that ran it works on the task from then on (item 31: no other session, no terminal);
           `factory resume` takes the task into any later session
  finish   the developer's verify, push and PR, in one go; refused without the report the developer wrote
  merge    on the lead's PC: CHECK again on the PR's head, the lead's vote, the squash, and every work item of the PR marked
           landed
"""
import html
import json
import os
import re
import subprocess
import time

from . import binding as BND
from . import boards as B
from . import claims, gatekeeper, launcher, secrets_scan, spec_check, verify

FIELD_LANDED = "Custom.FactoryLanded"
LANDING_KINDS = {"code", "data", "order"}            # contract: the task builds from the contract and may start at once
DEPENDENCY = re.compile(r"Dependency:\s*(\w+)(?:\s+on\s+([^<\n]+))?")
REQUEST_TAG = "request"


class Refused(Exception):
    pass


def _render(text):
    return "<pre>%s</pre>" % html.escape(text)


def _plain(value):
    s = re.sub(r"<br\s*/?>|</(?:div|p|li|pre)>", "\n", str(value or ""))
    return html.unescape(re.sub(r"<[^>]+>", "", s)).strip()


def same_text(stored, intended):
    """Boards rewrites rich text (tags, spaces at line ends): compare the words."""
    return " ".join(_plain(stored).split()) == " ".join(_plain(intended).split())


def _title_of(text):
    line = next((l.strip() for l in text.splitlines() if l.strip()), "")
    line = re.sub(r"^(subject|re|fw)\s*:\s*", "", line, flags=re.I)
    return line[:120] or "Request"


def file_request(boards, path, title=None, spec_path=None, item_type="User Story", iteration=None, area=None):
    """Files the request as received; with spec_path, puts the clarified spec in its acceptance (after spec-check passes).
    Running it again finds the item by its title and changes only what differs."""
    with open(path, encoding="utf-8") as f:
        text = f.read()
    spec = None
    if spec_path:
        with open(spec_path, encoding="utf-8") as f:
            spec = f.read()
        problems = spec_check.check(spec)
        if problems:
            raise Refused("the spec does not pass spec-check: " + "; ".join(problems))
    for label, body in (("the request", text), ("the spec", spec or "")):
        found = secrets_scan.find_secret(body)
        if found:
            raise Refused("%s holds what looks like a secret (%s): remove it first" % (label, found))
    title = title or _title_of(text)
    wanted = {"System.Description": "<p>The request as received, not reviewed:</p>" + _render(text)}
    if spec is not None:
        wanted["Microsoft.VSTS.Common.AcceptanceCriteria"] = _render(spec)
    found = boards.find(item_type, title)
    if not found:
        fields = dict(wanted, **{"System.Title": title, "System.Tags": REQUEST_TAG})
        if iteration:
            fields["System.IterationPath"] = iteration
        if area:
            fields["System.AreaPath"] = area
        item = boards.create(item_type, fields)
        return {"request": item["id"], "action": "created", "spec": spec is not None}
    item = boards.get(found[0])
    changed = {k: v for k, v in wanted.items() if not same_text(item["fields"].get(k), v)}
    if changed:
        boards.update(item["id"], changed, item["rev"])
    return {"request": item["id"], "action": "updated" if changed else "unchanged", "spec": spec is not None}


def parent_of(item):
    if item.get("parent"):
        return int(item["parent"])
    for r in item.get("relations") or []:
        if r.get("rel") == "System.LinkTypes.Hierarchy-Reverse":
            return int(r["url"].rsplit("/", 1)[-1])
    return None


def dependencies(item):
    """(kind, [keys]) from the line publish writes into the description."""
    m = DEPENDENCY.search(_plain(item["fields"].get("System.Description")))
    if not m:
        return "none", []
    return m.group(1), [k.strip() for k in (m.group(2) or "").split(",") if k.strip()]


def unlanded(boards, item, reachable=None):
    """The keys this task waits for: a code, data or order dependency whose task has not landed. Landed means a landing
    receipt (`factory merge` writes it: "PR <n> <commit>"), and, when `reachable` is given, that commit is on this task's base.
    A state of Closed or Done is not a receipt: an item closed by hand proves nothing reached the branch."""
    kind, keys = dependencies(item)
    if kind not in LANDING_KINDS or not keys:
        return []
    parent = parent_of(item)
    siblings = {c["fields"].get(B.FIELD_KEY): c for c in boards.children(parent)} if parent else {}
    waiting = []
    for key in keys:
        s = siblings.get(key)
        text = (s["fields"].get(FIELD_LANDED) or "").strip() if s else ""
        receipt = text.split() if RECEIPT.match(text) else []
        if s is None:
            waiting.append("%s (item missing)" % key)
        elif not receipt:
            closed = s["fields"].get("System.State") in ("Closed", "Done")
            waiting.append("%s (item %s%s)" % (key, s["id"], ", closed without a landing receipt" if closed else ""))
        elif reachable is not None and not reachable(receipt[2]):
            waiting.append("%s (item %s: %s %s is not on this base)" % (key, s["id"], receipt[0], receipt[1]))
    return waiting


RECEIPT = re.compile(r"^PR [0-9]+ [0-9a-f]{12,40}$")  # merge() writes the full commit; receipts of the first trial runs hold 12


def _on_base(repo, base, run=subprocess.run):
    """reachable(commit): is it on the base as it is now? The base is fetched once, at the first receipt checked, and pinned to
    that commit; a fetch that fails refuses (nothing has been claimed yet)."""
    pinned = {}

    def pin():
        if "sha" not in pinned:
            ref = base
            if base.startswith("origin/"):
                if run(["git", "-C", repo, "fetch", "-q", "origin", base[len("origin/"):]], capture_output=True).returncode:
                    raise Refused("%s could not be fetched: nothing was claimed" % base)
                ref = "FETCH_HEAD"
            r = run(["git", "-C", repo, "rev-parse", ref], capture_output=True, text=True)
            sha = (r.stdout or "").strip()
            if r.returncode or not re.match(r"^[0-9a-f]{40}$", sha):
                raise Refused("%s could not be read: nothing was claimed" % base)
            pinned["sha"] = sha
        return pinned["sha"]

    def reachable(commit):
        return run(["git", "-C", repo, "merge-base", "--is-ancestor", commit, pin()], capture_output=True).returncode == 0
    reachable.pin = pin                                # start() launches from this same commit
    return reachable


def in_current_sprint(boards, item):
    """None when the item may be worked now; else the reason. A row is worked only in the current iteration; a tracker with no
    calendar (the fake) has no current iteration, and then nothing is refused."""
    current = boards.current_iteration()
    if current is None:
        return None
    path = str(item["fields"].get("System.IterationPath") or "")
    if path != current and not path.startswith(current + "\\"):
        return "item %s is in %r, not the current sprint %r: move it into the sprint first" % (item["id"], path or "no sprint", current)
    return None


def start(boards, item_id, pc, pcs_root, repo, boards_spec, profile="coder", base=None, feature="F", me=None, old_pcs=()):
    launcher.check_folder_name(pc, "PC name")
    item = boards.get(item_id)
    outside = in_current_sprint(boards, item)
    if outside:
        raise Refused(outside)
    try:
        base = launcher.task_base(repo, profile, boards, base)       # the integration branch, never a main branch
    except launcher.LaunchRefused as e:
        raise Refused(str(e))
    reachable = _on_base(repo, base)
    waiting = unlanded(boards, item, reachable=reachable)
    if waiting:
        raise Refused("item %s waits for %s to land first" % (item_id, ", ".join(waiting)))
    commit = reachable.pin()                          # fetched and pinned before the claim, with or without dependencies
    claim = claims.claim(boards, item_id, pc, record_dir=os.path.join(launcher.pc_dir(pcs_root, pc), "claims"), me=me,
                         old_pcs=old_pcs)
    prepared = launcher.launch(item_id, pc, profile, pcs_root, repo, boards_spec, base=base, base_commit=commit, feature=feature)
    return dict(_take(BND.load(prepared["binding"])), claim=claim)


def _take(b):
    """This session works on the task from now on (its record, from CLAUDE_CODE_SESSION_ID); what the session needs to do it."""
    taken = BND.activate(b, BND.session_id())
    return {"item": b["item"], "worktree": b["worktree"], "branch": b.get("branch"), "base": b.get("base_sha"), "binding": b["_path"],
            "paths": b["paths"], "spec": b.get("spec"),
            "session": "this session works on the task" if taken else
                       "no Claude Code session id here: run factory resume %d inside the session that does the work" % b["item"]}


def resume(bpath, confirm=None):
    """Takes the task into this session, whichever it is (item 31): the binding must stand and the claim still hold. No other
    session keeps the task. Nothing is started."""
    if not os.path.exists(bpath):
        raise Refused("this PC holds no binding at %s: the task was not started here (factory start <item>)" % bpath)
    b = BND.load(bpath)
    if BND.revoked(b):
        raise Refused("this task's binding was revoked (%s): run factory start again" % BND.revoked(b))
    lost = (confirm or claims.confirm)(B.open_boards(b["boards"]), b)
    if lost:
        raise Refused("the claim no longer holds: %s" % lost)
    return _take(b)


def target_tip(b, run=subprocess.run):
    """The task's target as it is now, fetched: the branch must already contain it, so the evidence is about what will merge."""
    wt, branch = b["worktree"], b.get("target", "refs/heads/main").split("refs/heads/", 1)[-1]
    if run(["git", "-C", wt, "fetch", "-q", "origin", branch], capture_output=True).returncode:
        raise Refused("origin/%s could not be fetched: nothing was pushed" % branch)
    tip = run(["git", "-C", wt, "rev-parse", "FETCH_HEAD"], capture_output=True, text=True).stdout.strip()
    if run(["git", "-C", wt, "merge-base", "--is-ancestor", tip, "HEAD"], capture_output=True).returncode:
        raise Refused("origin/%s moved since this task started (now %s): run `factory update %s`, rerun the "
                      "tests, then finish again" % (branch, tip[:12], b.get("item", "<item>")))
    return tip


def _fetch(wt, branch):
    if subprocess.run(["git", "-C", wt, "fetch", "-q", "origin", branch], capture_output=True).returncode:
        raise Refused("origin/%s could not be fetched" % branch)
    return subprocess.run(["git", "-C", wt, "rev-parse", "FETCH_HEAD"], capture_output=True, text=True).stdout.strip()


def update(bpath, journal_path=None):
    """The developer's: bring the moved target (fetched now, pinned by its id) into the task branch as one merge commit.
    A merge voids the verify, the hunt and the refute: they run again on the merged tree."""
    from . import journal, merge
    b = BND.load(bpath)
    wt, branch = b["worktree"], b.get("target", "refs/heads/main").split("refs/heads/", 1)[-1]
    tip = _fetch(wt, branch)
    out = merge.merge_in(wt, tip, "Merge origin/%s (%s) into %s" % (branch, tip[:12], b["branch"]), allow_ff=False)
    if out["status"] in ("merged", "conflict") and journal_path:
        journal.synced(journal_path, tip, out["status"])
    return out


def sync(worktree, source="main"):
    """The lead's, when the pull request from the main branch conflicts: bring origin/<source> into the branch checked out at
    worktree, made from the integration branch — a fast-forward or one merge commit; a conflict waits for `factory resolved`.
    The lead pushes that branch and completes its pull request into the integration branch with a basic merge."""
    from . import merge
    if not subprocess.run(["git", "-C", worktree, "symbolic-ref", "-q", "HEAD"], capture_output=True).stdout.strip():
        raise Refused("the worktree is on no branch: check out the integration branch first")
    tip = _fetch(worktree, source)
    here = subprocess.run(["git", "-C", worktree, "symbolic-ref", "--short", "HEAD"], capture_output=True, text=True).stdout.strip()
    return merge.merge_in(worktree, tip, "Merge origin/%s (%s) into %s" % (source, tip[:12], here), allow_ff=True)


def _gate_dir(pcs_root, pc, name):
    return os.path.join(launcher.pc_dir(pcs_root, pc), "gates", launcher.check_folder_name(name, "gate name"))


def gate_cut(pcs_root, pc, name, repo, base):
    """The lead's gate: a detached worktree at the base's commit, where task branches are merged one at a time and checked
    once. A second cut says «already cut»; a half-made folder is refused."""
    from . import gitutil
    launcher.check_folder_name(pc, "PC name")
    wt = _gate_dir(pcs_root, pc, name)
    rec_path = os.path.join(os.path.dirname(wt), name + ".json")
    if os.path.exists(wt):
        if not os.path.exists(rec_path) or not subprocess.run(["git", "-C", wt, "rev-parse", "--verify", "-q", "HEAD"],
                                                               capture_output=True).stdout.strip():
            raise Refused("incomplete gate worktree at %s: remove it with `git worktree remove --force`, then cut again" % wt)
        with open(rec_path, encoding="utf-8") as f:
            return dict(json.load(f), status="already cut")
    sha = gitutil.git(["rev-parse", "--verify", base + "^{commit}"], repo)
    os.makedirs(os.path.dirname(wt), exist_ok=True)
    with gitutil.repo_lock(repo, "worktree"):
        gitutil.git(["worktree", "add", "--detach", wt, sha], repo)
    rec = {"gate": name, "worktree": wt, "base": base, "base_sha": sha, "base_tree": gitutil.tree_hash(wt), "merges": []}
    with open(rec_path, "w", encoding="utf-8") as f:
        json.dump(rec, f, indent=1)
    return dict(rec, status="cut")


def gate_merge(pcs_root, pc, name, ref):
    """One task branch into the gate, under the gate's merge lock: the commit before it is recorded, so it can be taken back."""
    from . import merge
    wt = _gate_dir(pcs_root, pc, name)
    rec_path = os.path.join(os.path.dirname(wt), name + ".json")
    if not os.path.exists(rec_path):
        raise Refused("no gate %s: cut it first (factory gate %s ...)" % (name, name))
    with open(rec_path, encoding="utf-8") as f:
        rec = json.load(f)
    out = merge.merge_in(wt, ref, "Merge %s into gate %s" % (ref, name), allow_ff=False)
    if out["status"] in ("merged", "up-to-date"):
        rec["merges"].append({"ref": ref, "pre": out["pre"], "head": out["head"], "tree": out["tree"], "status": out["status"]})
        with open(rec_path, "w", encoding="utf-8") as f:
            json.dump(rec, f, indent=1)
    return out


def _git(wt, *args, check=True):
    r = subprocess.run(["git", "-c", "core.quotepath=off"] + list(args), cwd=wt, capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode:
        raise Refused("git %s failed: %s" % (" ".join(args[:2]), r.stderr.strip()[:200]))
    return r.stdout.strip()


def _anc(wt, a, d):
    return subprocess.run(["git", "merge-base", "--is-ancestor", a, d], cwd=wt, capture_output=True).returncode == 0


def release(api, worktree, targets, repo_name):
    """The lead's release: the integration branch, pushed and checked whole, gets one pull request per main branch, in the
    given order. A target that would conflict needs its helper branch `<branch>-<target>` (pushed, carrying the work branch
    and that target's resolution); a helper that changes a file neither side changed stops with «source change required».
    The run stops at the first target it cannot open, and never completes a pull request."""
    from . import gitutil
    branch = _git(worktree, "symbolic-ref", "--short", "-q", "HEAD", check=False)
    if not branch:
        raise Refused("the worktree is on no branch: check out the integration branch")
    if branch in targets:
        raise Refused("%s is a main branch: release from the integration branch" % branch)
    if _git(worktree, "status", "--porcelain", "--untracked-files=no"):
        raise Refused("the tree has changes: commit them, check, push, then release")
    head = _git(worktree, "rev-parse", "HEAD")
    remote = _fetch(worktree, branch)
    if remote != head:
        raise Refused("origin/%s is %s, the branch is %s: push it first (the push is your own step)" % (branch, remote[:12], head[:12]))
    try:
        with open(os.path.join(worktree, ".verify", "evidence.json"), encoding="utf-8") as f:
            ev = json.load(f)
    except (OSError, ValueError):
        raise Refused("no CHECK evidence: run factory verify --full in this worktree")
    if not ev.get("ok") or not (ev.get("selection") or {}).get("full") or ev.get("tree") != gitutil.tree_hash(worktree):
        raise Refused("CHECK is not green on this tree with the full suite: run factory verify --full here")
    repo = api.repo_id(repo_name)
    out = []
    for target in targets:
        tip = _fetch(worktree, target)
        helper = "%s-%s" % (branch, target)
        helper_tip = subprocess.run(["git", "ls-remote", "origin", "refs/heads/" + helper], cwd=worktree, capture_output=True,
                                    text=True).stdout.split()
        source, source_ref = head, "refs/heads/" + branch
        if helper_tip:
            h = helper_tip[0]
            _git(worktree, "fetch", "-q", "origin", "refs/heads/%s" % helper)
            if not _anc(worktree, head, h) or not _anc(worktree, tip, h):
                out.append({"target": target, "status": "stopped", "why": "%s must contain both %s and origin/%s" % (helper, branch, target)})
                break
            conflicted = set(gitutil_probe(worktree, tip, head))
            base = _git(worktree, "merge-base", head, tip)
            theirs = set(p for p in _git(worktree, "diff", "--name-only", "-z", base, tip).split("\0") if p)
            touched = set(p for p in _git(worktree, "diff", "--name-only", "-z", head, h).split("\0") if p)
            own = sorted(touched - conflicted - theirs)
            if own:
                out.append({"target": target, "status": "stopped", "why": "source change required: %s changes %s, which "
                            "neither the work branch nor %s changed — make it in %s first" % (helper, ", ".join(own[:5]), target, branch)})
                break
            source, source_ref = h, "refs/heads/" + helper
        conflicts = gitutil_probe(worktree, tip, source)
        if conflicts:
            out.append({"target": target, "status": "stopped", "conflicts": conflicts[:20],
                        "why": "make %s from %s, merge origin/%s into it, resolve each hunk from both sides, gate it, push it, "
                               "then release again" % (helper, branch, target)})
            break
        pr_id = api.find_pr(repo, source_ref, "refs/heads/" + target)
        if pr_id is None:
            pr_id = api.create_pr(repo, {"sourceRefName": source_ref, "targetRefName": "refs/heads/" + target,
                                         "title": "Release %s into %s" % (branch, target),
                                         "description": "CHECK whole on tree %s (%s passed, %s failed). Completed only on the "
                                                        "lead's word." % (ev["tree"][:12], ev["counts"]["passed"],
                                                                          ev["counts"]["failed"])})
        out.append({"target": target, "status": "open", "pr": pr_id, "source": source_ref})
    return {"branch": branch, "head": head, "targets": out}


def gitutil_probe(worktree, target, source):
    try:
        return gatekeeper.probe(worktree, target, source)
    except gatekeeper.Refused as e:
        raise Refused(str(e))


def prune(boards, pcs_root, pc, days=30, apply=False, now=None):
    """Retention: a task's worktree and its session folders go when its item landed more than `days` ago; an item not landed
    stays and is listed. Paired by the binding (its recorded worktree), never by a folder's name; a link is removed as a link.
    Without apply, it only says what it would do."""
    now = now or time.time()
    folder = os.path.join(launcher.pc_dir(pcs_root, pc), "bindings")
    plan = {"remove": [], "kept": [], "applied": bool(apply)}
    for name in sorted(os.listdir(folder)) if os.path.isdir(folder) else []:
        if not name.endswith(".json"):
            continue
        bpath = os.path.join(folder, name)
        try:                                       # only the pairing is read: the item, its worktree, its state folder
            with open(bpath, encoding="utf-8") as f:
                b = json.load(f)
            int(b["item"])
        except (OSError, ValueError, KeyError, TypeError):
            plan["kept"].append({"binding": name, "why": "unreadable binding"})
            continue
        try:
            item = boards.get(b["item"])
        except Exception as e:
            plan["kept"].append({"item": b["item"], "why": "unreadable: %s" % str(e)[:80]})
            continue
        receipt = (item["fields"].get(FIELD_LANDED) or "").strip()
        if not receipt:
            plan["kept"].append({"item": b["item"], "why": "not landed"})
            continue
        sha = receipt.split()[-1]
        when = None
        wt = b.get("worktree")
        if wt and os.path.isdir(wt):
            stamp = subprocess.run(["git", "show", "-s", "--format=%ct", sha], cwd=wt, capture_output=True, text=True).stdout.strip()
            when = int(stamp) if stamp.isdigit() else None
        when = when or os.path.getmtime(bpath)
        age = (now - when) / 86400.0
        if age < days:
            plan["kept"].append({"item": b["item"], "why": "landed %.0f day(s) ago" % age})
            continue
        entry = {"item": b["item"], "worktree": wt, "state": b.get("state_dir"), "landed_days": int(age)}
        plan["remove"].append(entry)
        if apply:
            repo = b.get("repo")                 # the main checkout the worktree belongs to
            if wt and os.path.islink(wt):
                os.unlink(wt)
            elif wt and os.path.isdir(wt):
                r = subprocess.run(["git", "worktree", "remove", "--force", wt], cwd=repo or wt, capture_output=True, text=True)
                entry["worktree_removed"] = r.returncode == 0
            st = b.get("state_dir")
            if st and os.path.islink(st):
                os.unlink(st)
            elif st and os.path.isdir(st):
                import shutil
                shutil.rmtree(st, ignore_errors=True)
            os.remove(bpath)
    return plan


def finish(bpath, api, boards, run_verify=verify.run, push=launcher.push, base_now=target_tip):
    b = BND.load(bpath)
    wt = b["worktree"]
    if not os.path.exists(os.path.join(wt, ".verify", "report.md")):
        raise Refused("no .verify/report.md: write the report first (the evidence-report skill)")
    ev = run_verify(os.path.abspath(wt), base_now(b))
    if not ev["ok"]:
        raise Refused("verify failed: " + " | ".join(verify.tests_section(ev).splitlines()))
    record = push(bpath)
    opened = gatekeeper.open_pr(api, b, record, boards)
    BND.deactivate(b, BND.session_id())             # the session is free again; review comments: factory resume
    return {"verify": "passed", "head": record["head"][:12], **opened}


def merge(api, boards, pr_id, recheck=None, lead_merge=None):
    """On the lead's PC: gatekeeper.lead_merge (CHECK again on the PR's head in a fresh worktree, the lead's vote, the policies,
    the squash), then the PR's work items are marked landed. Running it again on a completed PR only marks what is not marked
    yet, so a Boards failure after the merge is retried, never left half done."""
    pr = api.pr(pr_id)
    repo = pr["repository"]["id"]
    result = {"pr": pr_id}
    if pr["status"] != "completed":
        result.update((lead_merge or gatekeeper.lead_merge)(api, pr_id, recheck))
        pr = api.pr(pr_id)
    result["status"] = pr["status"]
    if pr["status"] != "completed":
        raise Refused("PR %d is %s after the merge" % (pr_id, pr["status"]))
    landed = pr.get("lastMergeCommit")
    merged = landed.get("commitId") if isinstance(landed, dict) else None
    if not isinstance(merged, str) or not re.match(r"^[0-9a-f]{40}$", merged):
        raise Refused("PR %d is completed but Azure gave no landed commit: nothing is marked" % pr_id)
    receipt = "PR %d %s" % (pr_id, merged)
    landed, failed = [], []
    for item_id in api.pr_work_items(repo, pr_id):
        try:
            item = boards.get(item_id)
            if item["fields"].get(FIELD_LANDED) != receipt:
                boards.update(item["id"], {FIELD_LANDED: receipt}, item["rev"])
            landed.append(item["id"])
        except Exception as e:             # one item's failure does not stop the others; the rerun finishes the rest
            failed.append("%s (%s)" % (item_id, str(e)[:80]))
    result["landed"] = landed
    if failed:
        raise Refused("PR %d is merged, but these items are not marked landed: %s. Run factory merge %d again."
                      % (pr_id, ", ".join(failed), pr_id))
    return result
