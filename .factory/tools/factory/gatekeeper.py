"""The pull request's two sides, with no pipeline and no build agent: the developer opens it, the lead merges it on the lead's own PC.

open_pr (the developer, through `factory finish` or `factory open-pr`): creates or refreshes the PR from the frozen record, with
the developer's report and evidence as its description. It runs nothing in Azure.

lead_merge (the lead, through `factory merge`): checks the PR as it is now (active, settled, one linked item, claimed by the PR's
author, no auto-complete), then re-runs CHECK itself on the PR's head in a fresh worktree on the lead's PC, never trusting the
developer's evidence; only then the lead's vote, every blocking policy approved, and a squash merge of exactly that head, with
the lead's own token.

What this does not give: a check run where no person can change it. The lead's PC is trusted, so the lead's own review and the
lead's re-run of CHECK are the gate (an accepted risk the lead takes, .factory/FACTORY.md «Accepted risk: no protected run»).
"""
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import time

from . import prprep

# Azure evaluates this one against the PR's pending completion options, empty until a completion names its strategy, so its
# evaluation reads rejected on a correct PR; the merge reads whether it allows the squash it will ask for.
MERGE_STRATEGY_POLICY_TYPE = "fa4e907d-c16b-4a4c-9dfa-4916e5d171ab"
COMPLETION_WAIT_SECONDS = 120
POLICY_WAIT_SECONDS = 60


class Refused(Exception):
    pass


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def _current(api, pr_id):
    """The PR, its repository, its head and its latest iteration, refused unless the PR is active and settled."""
    pr = api.pr(pr_id)
    if pr.get("status") != "active":
        raise Refused("PR %d is %s, not active" % (pr_id, pr.get("status")))
    repo = pr["repository"]["id"]
    head = pr["lastMergeSourceCommit"]["commitId"]
    last = max(api.iterations(repo, pr_id), key=lambda i: i["id"])
    if last["sourceRefCommit"]["commitId"] != head:
        raise Refused("PR %d's latest iteration %d is %s, its source %s: the push has not settled" % (
            pr_id, last["id"], last["sourceRefCommit"]["commitId"][:12], head[:12]))
    return pr, repo, head, last["id"]


# ---- the lead's merge ----

def check_pr(api, pr, repo):
    """Every reason the PR may not be merged as it stands, before CHECK runs; empty when it may."""
    from . import boards as B
    pr_id = pr["pullRequestId"]
    reasons = []
    if pr.get("autoCompleteSetBy"):
        reasons.append("auto-complete is set on PR %d: the factory completes a PR only through factory merge" % pr_id)
    linked = sorted(api.pr_work_items(repo, pr_id))
    if len(linked) != 1:
        return reasons + ["PR %d is linked to %s; a task's PR is linked to its one item" % (pr_id, linked or "no item")]
    item = linked[0]
    if not pr.get("title", "").startswith("AB#%d " % item):
        reasons.append("PR %d's title does not start with AB#%d" % (pr_id, item))
    fields = api.item(item)["fields"]
    if not fields.get(B.FIELD_CLAIM_PC):
        reasons.append("item %d is not claimed" % item)
    assignee = (fields.get("System.AssignedTo") or {}).get("id")
    if not assignee or assignee != (pr.get("createdBy") or {}).get("id"):
        reasons.append("PR %d's author is not item %d's Assigned To" % (pr_id, item))
    return reasons


def check_evidence(api, repo, head, ev):
    """The lead's own CHECK: green, the full suite, and made on exactly the tree of the PR's head."""
    reasons = []
    if ev.get("ok") is not True:
        reasons.append("CHECK failed on the PR's head: %s" % ", ".join(
            "%s exit %s" % (c.get("label"), c.get("exit")) for c in ev.get("commands") or [] if c.get("exit")) or "see verify.log")
    if not (ev.get("selection") or {}).get("full"):
        reasons.append("CHECK did not run the full suite")
    tree = api.commit_tree(repo, head)
    if ev.get("tree") != tree:
        reasons.append("CHECK ran on tree %s; the PR's head has tree %s" % (str(ev.get("tree"))[:12], tree[:12]))
    return reasons


MERGE_SETTING = {"squash": "allowSquash", "noFastForward": "allowNoFastForward"}


def check_policies(api, pr, strategy="squash"):
    """Every blocking policy that is not approved; the merge-strategy policy is read for the merge type the completion uses
    (a squash for a task, a basic merge for the sync from main)."""
    reasons = []
    for e in api.evaluations(pr):
        cfg = e["configuration"]
        if not cfg.get("isEnabled") or not cfg.get("isBlocking"):
            continue
        if cfg["type"]["id"] == MERGE_STRATEGY_POLICY_TYPE:
            if not (cfg.get("settings") or {}).get(MERGE_SETTING[strategy]):
                reasons.append("the merge-strategy policy does not allow a %s merge" % strategy)
            continue
        if e.get("status") != "approved":
            reasons.append("the policy %s is %s" % (cfg["type"].get("displayName", cfg["type"]["id"]), e.get("status")))
    return reasons


def _git(root, *args):
    r = subprocess.run(["git", *args], cwd=root, capture_output=True, text=True)
    if r.returncode:
        raise Refused("git %s failed: %s" % (" ".join(args[:2]), r.stderr.strip()[:200]))
    return r.stdout.strip()


def recheck_locally(root, pr, head, run_verify=None):
    """CHECK on the PR's head, in a fresh worktree of the lead's own clone at root. The source branch must still be at head, and
    the target's tip must already be in head (the developer ran factory update), so the squash lands exactly head's tree."""
    from . import verify
    run_verify = run_verify or (lambda wt, base: verify.run(wt, base, full=True))
    source, target = pr["sourceRefName"], pr["targetRefName"]
    tips = dict((ref, sha) for sha, ref in (l.split("\t") for l in _git(root, "ls-remote", "origin", source, target).splitlines()))
    if tips.get(source) != head:
        raise Refused("origin's %s is %s, the PR's head %s: wait for the push to settle" % (
            source, (tips.get(source) or "absent")[:12], head[:12]))
    if target not in tips:
        raise Refused("origin has no %s" % target)
    _git(root, "fetch", "-q", "origin", source, target)
    base = tips[target]
    if subprocess.run(["git", "merge-base", "--is-ancestor", base, head], cwd=root).returncode != 0:
        raise Refused("the PR's head does not contain %s's tip %s: the developer runs factory update, verify and push again"
                      % (target, base[:12]))
    wt = tempfile.mkdtemp(prefix="factory-merge-")
    os.rmdir(wt)
    _git(root, "worktree", "add", "-q", "--detach", wt, head)
    try:
        return run_verify(wt, base)
    finally:
        subprocess.run(["git", "worktree", "remove", "--force", wt], cwd=root, capture_output=True)
        shutil.rmtree(wt, ignore_errors=True)


def lead_merge(api, pr_id, recheck, sleep=time.sleep, wait_seconds=COMPLETION_WAIT_SECONDS, policy_seconds=POLICY_WAIT_SECONDS):
    """The PR's checks, the lead's own CHECK, the lead's vote, every blocking policy approved, then a squash of exactly the head.
    recheck(pr, head) returns the evidence of the lead's CHECK (recheck_locally in the CLI)."""
    pr, repo, head, _ = _current(api, pr_id)
    reasons = check_pr(api, pr, repo)
    if reasons:
        raise Refused("; ".join(reasons))
    ev = recheck(pr, head)
    reasons = check_evidence(api, repo, head, ev)
    if reasons:
        raise Refused("; ".join(reasons))
    api.vote(repo, pr_id, 10)
    deadline = time.monotonic() + policy_seconds
    while True:                                     # the reviewer policies read the vote a moment after it is cast
        pr, repo, head_now, _ = _current(api, pr_id)
        if head_now != head:
            raise Refused("PR %d moved to %s during the merge: run factory merge %d again" % (pr_id, head_now[:12], pr_id))
        reasons = check_policies(api, pr)
        if not reasons or time.monotonic() > deadline:
            break
        sleep(5)
    if reasons:
        raise Refused("; ".join(reasons))
    api.complete(repo, pr_id, head, pr["title"])
    for _ in range(max(1, wait_seconds // 5)):
        now = api.pr(pr_id)
        if now.get("status") == "completed":
            return {"pr": pr_id, "head": head, "check": ev.get("counts"), "merge": (now.get("lastMergeCommit") or {}).get("commitId")}
        sleep(5)
    raise Refused("PR %d did not complete within %d s: merge status %s" % (pr_id, wait_seconds, now.get("mergeStatus")))


# ---- the developer's side ----

def probe(worktree, target, source):
    """Would source merge into target cleanly? git merge-tree, nothing written to any branch: [] when clean, else the
    conflicted paths. An exit of 128 or more is an error, never a conflict."""
    r = subprocess.run(["git", "-c", "core.quotepath=off", "merge-tree", "--write-tree", "--name-only", "--no-messages", "-z",
                        target, source], cwd=worktree, capture_output=True)
    if r.returncode == 0:
        return []
    if r.returncode == 1:
        parts = [p.decode("utf-8", "replace") for p in r.stdout.split(b"\0") if p]
        return sorted(set(parts[1:])) or ["(unnamed)"]      # the first entry is the tree id
    raise Refused("git merge-tree failed (exit %d): %s" % (r.returncode, r.stderr.decode("utf-8", "replace").strip()[:200]))


def open_pr(api, binding, record, boards):
    """Creates (or refreshes) the PR from the frozen record, the report and evidence as its description. The evidence and the
    report on disk must still be the bytes the record froze. Nothing is queued: the lead's factory merge checks it."""
    wt = binding["worktree"]
    with open(os.path.join(wt, ".verify", "evidence.json"), "rb") as f:
        ev_bytes = f.read()
    with open(os.path.join(wt, ".verify", "report.md"), "rb") as f:
        report_bytes = f.read()
    if sha256(ev_bytes) != record["verify_digest"] or sha256(report_bytes) != record["report_digest"]:
        raise Refused("the evidence or the report changed after the push: verify and push again")
    title = boards.get(record["item"])["fields"].get("System.Title", "work")
    shown = prprep.prepare(record["item"], title, report_bytes.decode("utf-8"), json.loads(ev_bytes.decode("utf-8")), record)
    target_ref = "refs/remotes/origin/" + record["target"].split("refs/heads/", 1)[-1]
    conflicts = probe(wt, target_ref, record["head"])
    if conflicts:
        raise Refused("the PR would conflict with %s on %s: run factory update, verify and push again"
                      % (target_ref, ", ".join(conflicts[:5])))
    repo = api.repo_id(binding["repo_name"])
    source = "refs/heads/" + record["branch"]
    pr_id = api.find_pr(repo, source, record["target"])
    if pr_id is None:
        pr_id = api.create_pr(repo, {"sourceRefName": source, "targetRefName": record["target"], "title": shown["title"],
                                     "description": shown["description"], "workItemRefs": [{"id": str(record["item"])}]})
    else:
        api.update_pr(repo, pr_id, {"title": shown["title"], "description": shown["description"]})
    return {"pr": pr_id}


# ---- Azure DevOps ----

class AzureApi:
    """The calls the PR's two sides make, through the factory's pinned client and the person's own token."""

    def __init__(self):
        from . import azdo
        self.az = azdo

    def _call(self, what, method, path, body=None, version=None, ok=(200, 201, 202, 204)):
        kw = {"body": body}
        if version:
            kw["version"] = version
        status, data = self.az.call(method, path, **kw)
        if status not in ok:
            raise Refused("%s: HTTP %s %s" % (what, status, (data or {}).get("message", "")))
        return data

    def pr(self, pr_id):
        return self._call("reading PR %d" % pr_id, "GET", "git/pullrequests/%d" % pr_id)

    def iterations(self, repo, pr_id):
        return self._call("reading PR %d's iterations" % pr_id, "GET",
                          "git/repositories/%s/pullRequests/%d/iterations" % (repo, pr_id))["value"]

    def pr_work_items(self, repo, pr_id):
        refs = self._call("reading PR %d's items" % pr_id, "GET", "git/repositories/%s/pullRequests/%d/workitems" % (repo, pr_id))
        return [int(r["id"]) for r in refs["value"]]

    def item(self, item_id):
        return self._call("reading item %d" % item_id, "GET", "wit/workitems/%d" % item_id)

    def commit_tree(self, repo, sha):
        return self._call("reading commit %s" % sha[:12], "GET", "git/repositories/%s/commits/%s" % (repo, sha))["treeId"]

    def evaluations(self, pr):
        import urllib.parse
        artifact = "vstfs:///CodeReview/CodeReviewId/%s/%d" % (pr["repository"]["project"]["id"], pr["pullRequestId"])
        return self._call("reading PR %d's policies" % pr["pullRequestId"], "GET",
                          "policy/evaluations?artifactId=" + urllib.parse.quote(artifact, safe=""), version="7.1-preview.1")["value"]

    def complete(self, repo, pr_id, head, message, strategy="squash", delete_source=True):
        return self._call("completing PR %d" % pr_id, "PATCH", "git/repositories/%s/pullrequests/%d" % (repo, pr_id), {
            "status": "completed", "lastMergeSourceCommit": {"commitId": head},
            "completionOptions": {"mergeStrategy": strategy, "deleteSourceBranch": delete_source, "transitionWorkItems": False,
                                  "mergeCommitMessage": message, "bypassPolicy": False}})

    def repo_id(self, name):
        return self._call("reading repository %s" % name, "GET", "git/repositories/%s" % name)["id"]

    def find_pr(self, repo, source, target):
        found = self._call("finding the PR", "GET", "git/repositories/%s/pullrequests?searchCriteria.status=active"
                           "&searchCriteria.sourceRefName=%s&searchCriteria.targetRefName=%s" % (repo, source, target))["value"]
        return found[0]["pullRequestId"] if found else None

    def create_pr(self, repo, body):
        return self._call("creating the PR", "POST", "git/repositories/%s/pullrequests" % repo, body)["pullRequestId"]

    def update_pr(self, repo, pr_id, body):
        return self._call("updating PR %d" % pr_id, "PATCH", "git/repositories/%s/pullrequests/%d" % (repo, pr_id), body)

    def vote(self, repo, pr_id, vote):
        status, data = self.az.call("GET", "connectionData", org_level=True, version="7.1-preview")
        if status != 200:
            raise Refused("reading who is signed in: HTTP %s" % status)
        me = data["authenticatedUser"]["id"]
        return self._call("voting on PR %d" % pr_id, "PUT", "git/repositories/%s/pullRequests/%d/reviewers/%s" % (repo, pr_id, me),
                          {"vote": vote})
