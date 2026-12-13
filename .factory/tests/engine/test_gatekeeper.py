"""The PR's two sides with no pipeline: the developer's open_pr queues nothing, and the lead's merge re-runs CHECK on the PR's
head on the lead's PC before the vote, the policies and the squash."""
import copy
import json
import os
import subprocess
import unittest
from unittest import mock

import _util
from factory import boards as B
from factory import gatekeeper as G
from factory import gitutil, prprep

REPO, PROJECT, PR, ITEM = "repo-1", "proj-1", 41, 1212
HEAD, OLD_HEAD, TREE = "a" * 40, "b" * 40, "c" * 40
PERSON, OTHER, LEAD = "person-id", "someone-else", "lead-id"
REPORT = "\n".join(["RESULT: the cancel endpoint", "SCOPE: src/Orders.Api/Cancel", "REUSE: none", "CLEANUP: none",
                    "TESTS: (regenerated)", "MODELS: coder opus", "UNVERIFIED: none", "RISKS: none"]) + "\n"
EVIDENCE = {"artifact_type": "verify", "schema_version": 1, "tree": TREE, "base": "d" * 40, "factory_release": "0.1.0-pilot",
            "commands": [{"label": "server", "command": "dotnet test", "exit": 0, "counts": {"passed": 2, "failed": 0, "skipped": 0},
                          "summary_found": True}],
            "counts": {"passed": 2, "failed": 0, "skipped": 0}, "selection": {"tests": [], "client": [], "full": True},
            "changed": ["src/Orders.Api/Cancel/A.cs"], "at": "2026-12-10T00:00:00Z", "ok": True}


def record():
    ev, rep = json.dumps(EVIDENCE, indent=1).encode(), REPORT.encode()
    return {"artifact_type": "publication-record", "schema_version": 1, "item": ITEM, "generation": 3,
            "branch": "feature/1212-cancel-endpoint", "head": HEAD, "tree": TREE, "verify_digest": G.sha256(ev),
            "report_digest": G.sha256(rep), "factory_release": "0.1.0-pilot", "base": "d" * 40, "target": "refs/heads/sprint/07"}


def policy(name, status, type_id=None, blocking=True, **settings):
    return {"status": status, "configuration": {"isEnabled": True, "isBlocking": blocking,
                                                "type": {"id": type_id or name, "displayName": name}, "settings": settings}}


class FakeApi:
    """The parts of Azure DevOps the merge reads and writes, as plain data. The required reviewer's policy turns approved
    when the lead votes."""

    def __init__(self):
        shown = prprep.prepare(ITEM, "Cancel endpoint", REPORT, EVIDENCE, record())
        self.prs = {PR: {"pullRequestId": PR, "status": "active", "repository": {"id": REPO, "project": {"id": PROJECT}},
                         "sourceRefName": "refs/heads/feature/1212-cancel-endpoint", "targetRefName": "refs/heads/sprint/07",
                         "lastMergeSourceCommit": {"commitId": HEAD}, "createdBy": {"id": PERSON},
                         "title": shown["title"], "description": shown["description"]}}
        self.iters = {PR: [{"id": 1, "sourceRefCommit": {"commitId": OLD_HEAD}}, {"id": 2, "sourceRefCommit": {"commitId": HEAD}}]}
        self.links = {PR: [ITEM]}
        self.items = {ITEM: {"id": ITEM, "fields": {B.FIELD_CLAIM_PC: "dev3", B.FIELD_CLAIM_GEN: 3, "System.AssignedTo": {"id": PERSON},
                                                    "System.Title": "Cancel endpoint"}}}
        self.trees = {HEAD: TREE, OLD_HEAD: "e" * 40}
        self.evals = {PR: [policy("Required reviewers", "queued"), policy("Work item linking", "approved"),
                           policy("Require a merge strategy", "rejected", G.MERGE_STRATEGY_POLICY_TYPE, allowSquash=True),
                           policy("Optional", "rejected", blocking=False)]}
        self.votes, self.completed = [], []

    def pr(self, pr_id):
        return copy.deepcopy(self.prs[pr_id])

    def iterations(self, repo, pr_id):
        return copy.deepcopy(self.iters[pr_id])

    def pr_work_items(self, repo, pr_id):
        return list(self.links[pr_id])

    def item(self, item_id):
        return copy.deepcopy(self.items[item_id])

    def commit_tree(self, repo, sha):
        return self.trees[sha]

    def evaluations(self, pr):
        return copy.deepcopy(self.evals[pr["pullRequestId"]])

    def vote(self, repo, pr_id, vote):
        self.votes.append((pr_id, vote))
        for e in self.evals[pr_id]:
            if e["configuration"]["type"]["displayName"] == "Required reviewers":
                e["status"] = "approved"

    def complete(self, repo, pr_id, head, message):
        self.completed.append((pr_id, head, message))
        self.prs[pr_id]["status"] = "completed"
        self.prs[pr_id]["lastMergeCommit"] = {"commitId": "f" * 40}


class LeadMergeTests(unittest.TestCase):
    def setUp(self):
        self.api = FakeApi()
        self.ev = copy.deepcopy(EVIDENCE)
        self.rechecked = []

    def recheck(self, pr, head):
        self.rechecked.append(head)
        return self.ev

    def merge(self):
        return G.lead_merge(self.api, PR, self.recheck, sleep=lambda s: None, policy_seconds=0)

    def assertRefused(self, words):
        with self.assertRaises(G.Refused) as cm:
            self.merge()
        self.assertIn(words, str(cm.exception))
        self.assertEqual(self.api.completed, [])

    def test_the_leads_own_check_then_the_vote_then_a_squash_of_exactly_the_head(self):
        out = self.merge()
        self.assertEqual(self.rechecked, [HEAD])
        self.assertEqual(self.api.votes, [(PR, 10)])
        self.assertEqual(self.api.completed, [(PR, HEAD, self.api.prs[PR]["title"])])
        self.assertEqual((out["head"], out["merge"], out["check"]["passed"]), (HEAD, "f" * 40, 2))

    def test_a_red_check_on_the_head_is_refused_before_the_vote(self):
        self.ev["ok"] = False
        self.ev["commands"][0]["exit"] = 1
        self.assertRefused("CHECK failed on the PR's head: server exit 1")
        self.assertEqual(self.api.votes, [])

    def test_a_check_that_was_not_the_full_suite_is_refused(self):
        self.ev["selection"]["full"] = False
        self.assertRefused("full suite")

    def test_a_check_on_another_tree_is_refused(self):
        self.ev["tree"] = "e" * 40
        self.assertRefused("the PR's head has tree")

    def test_the_prs_own_facts_are_checked_before_check_runs(self):
        for change, words in ((lambda a: a.prs[PR].update(autoCompleteSetBy={"id": PERSON}), "auto-complete"),
                              (lambda a: a.links.update({PR: [ITEM, 7]}), "linked to"),
                              (lambda a: a.prs[PR].update(title="Cancel endpoint"), "does not start with AB#1212"),
                              (lambda a: a.items[ITEM]["fields"].pop(B.FIELD_CLAIM_PC), "not claimed"),
                              (lambda a: a.prs[PR].update(createdBy={"id": OTHER}), "not item 1212's Assigned To")):
            with self.subTest(words=words):
                self.setUp()
                change(self.api)
                self.assertRefused(words)
                self.assertEqual((self.rechecked, self.api.votes), ([], []))

    def test_an_unsettled_or_closed_pr_is_refused(self):
        self.api.iters[PR].append({"id": 3, "sourceRefCommit": {"commitId": OLD_HEAD}})
        self.assertRefused("has not settled")
        self.setUp()
        self.api.prs[PR]["status"] = "abandoned"
        self.assertRefused("abandoned, not active")

    def test_a_blocking_policy_not_approved_after_the_vote_is_refused(self):
        self.api.evals[PR][1]["status"] = "rejected"
        self.assertRefused("Work item linking is rejected")

    def test_a_merge_strategy_without_squash_is_refused(self):
        self.api.evals[PR][2]["configuration"]["settings"]["allowSquash"] = False
        self.assertRefused("does not allow a squash merge")

    def test_a_push_during_the_merge_is_refused(self):
        def moved(pr, head):
            self.api.prs[PR]["lastMergeSourceCommit"] = {"commitId": OLD_HEAD}
            self.api.iters[PR].append({"id": 3, "sourceRefCommit": {"commitId": OLD_HEAD}})
            return self.ev
        with self.assertRaises(G.Refused) as cm:
            G.lead_merge(self.api, PR, moved, sleep=lambda s: None, policy_seconds=0)
        self.assertIn("moved to", str(cm.exception))
        self.assertEqual(self.api.completed, [])

    def test_the_reviewer_policy_is_read_again_until_it_takes_the_vote(self):
        late = {"reads": 0}
        real = self.api.evaluations

        def slow(pr):
            late["reads"] += 1
            evals = real(pr)
            if late["reads"] == 1:
                evals[0]["status"] = "queued"
            return evals
        self.api.evaluations = slow
        G.lead_merge(self.api, PR, self.recheck, sleep=lambda s: None, policy_seconds=60)
        self.assertEqual((late["reads"], len(self.api.completed)), (2, 1))


def git(cwd, *a):
    return subprocess.run(["git"] + list(a), cwd=cwd, check=True, capture_output=True, text=True).stdout.strip()


def write(root, rel, text):
    path = os.path.join(root, *rel.split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


class RecheckTests(unittest.TestCase):
    """The lead's CHECK runs in a fresh worktree of the lead's clone, at the PR's head, which must already hold the target."""

    def setUp(self):
        self.d = _util.tempdir(self, "factory-merge-")
        origin = os.path.join(self.d, "origin.git")
        git(self.d, "init", "-q", "--bare", "-b", "main", origin)
        self.dev = os.path.join(self.d, "dev")
        git(self.d, "clone", "-q", origin, self.dev)
        git(self.dev, "config", "user.email", "t@t"); git(self.dev, "config", "user.name", "t")
        write(self.dev, "a.txt", "one\n"); git(self.dev, "add", "-A"); git(self.dev, "commit", "-qm", "base")
        git(self.dev, "push", "-q", "origin", "HEAD:refs/heads/sprint/07")
        git(self.dev, "checkout", "-q", "-b", "feature/1-x")
        write(self.dev, "b.txt", "work\n"); git(self.dev, "add", "-A"); git(self.dev, "commit", "-qm", "work")
        git(self.dev, "push", "-q", "origin", "feature/1-x")
        self.head = git(self.dev, "rev-parse", "HEAD")
        self.lead = os.path.join(self.d, "lead")
        git(self.d, "clone", "-q", origin, self.lead)
        self.pr = {"sourceRefName": "refs/heads/feature/1-x", "targetRefName": "refs/heads/sprint/07"}
        self.ran = []

    def verify(self, wt, base):
        self.ran.append((git(wt, "rev-parse", "HEAD"), base, gitutil.tree_hash(wt), os.path.isdir(wt)))
        return {"ok": True}

    def test_check_runs_at_the_head_against_the_targets_tip_and_the_worktree_is_removed(self):
        self.assertEqual(G.recheck_locally(self.lead, self.pr, self.head, run_verify=self.verify), {"ok": True})
        base = git(self.lead, "rev-parse", "origin/sprint/07")
        (ran_head, ran_base, tree, _), = self.ran
        self.assertEqual((ran_head, ran_base, tree), (self.head, base, git(self.lead, "rev-parse", self.head + "^{tree}")))
        self.assertEqual(git(self.lead, "worktree", "list").count("\n"), 0)

    def test_a_head_the_branch_no_longer_has_is_refused(self):
        write(self.dev, "c.txt", "more\n"); git(self.dev, "add", "-A"); git(self.dev, "commit", "-qm", "more")
        git(self.dev, "push", "-q", "origin", "feature/1-x")
        with self.assertRaises(G.Refused) as cm:
            G.recheck_locally(self.lead, self.pr, self.head, run_verify=self.verify)
        self.assertIn("wait for the push to settle", str(cm.exception))
        self.assertEqual(self.ran, [])

    def test_a_head_without_the_targets_tip_is_refused(self):
        other = os.path.join(self.d, "other")
        git(self.d, "clone", "-q", "-b", "sprint/07", os.path.join(self.d, "origin.git"), other)
        git(other, "config", "user.email", "t@t"); git(other, "config", "user.name", "t")
        write(other, "z.txt", "landed\n"); git(other, "add", "-A"); git(other, "commit", "-qm", "landed")
        git(other, "push", "-q", "origin", "sprint/07")
        with self.assertRaises(G.Refused) as cm:
            G.recheck_locally(self.lead, self.pr, self.head, run_verify=self.verify)
        self.assertIn("factory update", str(cm.exception))
        self.assertEqual(self.ran, [])


class OpenPrTests(unittest.TestCase):
    def test_the_pr_is_opened_with_the_report_and_nothing_is_queued(self):
        d = _util.tempdir(self, "factory-open-")
        rec = record()
        write(d, ".verify/evidence.json", json.dumps(EVIDENCE, indent=1))
        write(d, ".verify/report.md", REPORT)
        for name in (".verify/evidence.json", ".verify/report.md"):      # the bytes the record froze, whatever the platform wrote
            with open(os.path.join(d, *name.split("/")), "wb") as f:
                f.write(json.dumps(EVIDENCE, indent=1).encode() if name.endswith("json") else REPORT.encode())
        created = []

        class Api:                                   # no queue, no pipeline: calling one would fail the test
            def repo_id(self, name): return REPO
            def find_pr(self, repo, source, target): return None
            def create_pr(self, repo, body): created.append(body); return PR

        boards = mock.Mock()
        boards.get.return_value = {"fields": {"System.Title": "Cancel endpoint"}}
        with mock.patch.object(G, "probe", lambda *a: []):
            out = G.open_pr(Api(), {"worktree": d, "repo_name": "Product"}, rec, boards)
        self.assertEqual(out, {"pr": PR})
        self.assertIn("RESULT: the cancel endpoint", created[0]["description"])
        self.assertEqual(created[0]["workItemRefs"], [{"id": str(ITEM)}])


if __name__ == "__main__":
    unittest.main()
