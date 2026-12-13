"""factory review-pr: the lead's AI reviews one task PR and merges it, returns it or escalates it, with no click from the lead.

Stand-ins only: the Boards file (boards.FakeBoards), a fake Azure `call` behind the real AzureApi, a fake Codex runner, a fake
CHECK, and a small git repository for the PR's diff. Nothing reaches Azure or Codex."""
import contextlib
import io
import json
import os
import re
import subprocess
import unittest
import urllib.parse
from unittest import mock

import _util
from factory import boards as B
from factory import cycle, gatekeeper as G, prreview, register, review

REPO, PROJECT, PR, OTHER_PR, STORY, ITEM = "repo-1", "proj-1", 41, 42, 1200, 1212
PERSON, LEAD = "person-id", "lead-id"
TARGET, SOURCE = "refs/heads/sprint/07", "refs/heads/task/1212-cancel-endpoint"
TREE = "c" * 40
CONFIG = {"branches": {"integration": "sprint/{sprint}"}, "release": {"targets": ["main"]},
          "reviewer": {"model": "m", "effort": "high"},
          "data": {"migrations": "src/Orders.Data/Migrations/**", "model_globs": ["src/Orders.Domain/**/*.cs"]}}


def git(cwd, *args):
    return subprocess.run(["git", "-c", "core.quotepath=off"] + list(args), cwd=cwd, capture_output=True, text=True,
                          encoding="utf-8", check=True).stdout.strip()


def write(root, rel, text):
    path = os.path.join(root, *rel.split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)


class FakeAzure:
    """Azure DevOps as plain data, reached through the same `call(method, path, ...)` the real client exposes. Work items are
    read from the Boards file, so the PR's checks and the register see one truth."""

    def __init__(self, boards, head):
        self.boards = boards
        self.prs = {PR: self._pr(PR, SOURCE, TARGET, head)}
        self.iters = {PR: [{"id": 1, "sourceRefCommit": {"commitId": head}}]}
        self.links = {PR: [ITEM]}
        self.files = {PR: ["/src/Orders.Api/Cancel/A.cs"]}
        self.evals = [{"status": "queued", "configuration": {"isEnabled": True, "isBlocking": True,
                                                             "type": {"id": "rr", "displayName": "Required reviewers"}}}]
        self.log = []        # ("comment", text, path) / ("vote", n) / ("complete", head)

    def _pr(self, pr_id, source, target, head):
        return {"pullRequestId": pr_id, "status": "active", "repository": {"id": REPO, "project": {"id": PROJECT}},
                "sourceRefName": source, "targetRefName": target, "lastMergeSourceCommit": {"commitId": head},
                "createdBy": {"id": PERSON}, "title": "AB#%d Cancel endpoint" % ITEM, "description": "RESULT: the cancel endpoint",
                "mergeStatus": "succeeded"}

    def add_pr(self, pr_id, files, target=TARGET):
        self.prs[pr_id] = self._pr(pr_id, "refs/heads/task/1300-other-thing", target, "9" * 40)
        self.iters[pr_id] = [{"id": 1, "sourceRefCommit": {"commitId": "9" * 40}}]
        self.files[pr_id] = ["/" + f for f in files]

    def actions(self, kind):
        return [x for x in self.log if x[0] == kind]

    def call(self, method, path, body=None, version=None, org_level=False, timeout=None):
        m = re.match(r"^git/pullrequests/(\d+)$", path)
        if m and method == "GET":
            return 200, json.loads(json.dumps(self.prs[int(m.group(1))]))
        base = "git/repositories/%s/" % REPO
        if path.startswith(base + "pullrequests?"):
            q = urllib.parse.parse_qs(path.split("?", 1)[1])
            want = q.get("searchCriteria.targetRefName", [None])[0]
            return 200, {"value": [p for p in self.prs.values() if p["status"] == "active" and p["targetRefName"] == want]}
        m = re.match(r"^git/repositories/%s/pullRequests/(\d+)/iterations$" % REPO, path)
        if m:
            return 200, {"value": self.iters[int(m.group(1))]}
        m = re.match(r"^git/repositories/%s/pullRequests/(\d+)/iterations/(\d+)/changes" % REPO, path)
        if m:
            return 200, {"changeEntries": [{"item": {"path": p}} for p in self.files[int(m.group(1))]]}
        m = re.match(r"^git/repositories/%s/pullRequests/(\d+)/workitems$" % REPO, path)
        if m:
            return 200, {"value": [{"id": str(i)} for i in self.links[int(m.group(1))]]}
        m = re.match(r"^git/repositories/%s/pullRequests/(\d+)/threads$" % REPO, path)
        if m and method == "POST":
            ctx = body.get("threadContext") or {}
            self.log.append(("comment", body["comments"][0]["content"], ctx.get("filePath")))
            return 200, {"id": len(self.log)}
        m = re.match(r"^wit/workitems/(\d+)", path)
        if m:
            return 200, self.boards.get(int(m.group(1)))
        m = re.match(r"^git/repositories/%s/commits/(\w+)$" % REPO, path)
        if m:
            return 200, {"treeId": TREE}
        if path.startswith("policy/evaluations"):
            return 200, {"value": json.loads(json.dumps(self.evals))}
        if path == "connectionData":
            return 200, {"authenticatedUser": {"id": LEAD}}
        m = re.match(r"^git/repositories/%s/pullRequests/(\d+)/reviewers/%s$" % (REPO, LEAD), path)
        if m and method == "PUT":
            self.log.append(("vote", body["vote"]))
            self.evals[0]["status"] = "approved"
            return 200, {}
        m = re.match(r"^git/repositories/%s/pullrequests/(\d+)$" % REPO, path)
        if m and method == "PATCH" and body.get("status") == "completed":
            pr = self.prs[int(m.group(1))]
            self.log.append(("complete", body["lastMergeSourceCommit"]["commitId"]))
            pr["status"], pr["lastMergeCommit"] = "completed", {"commitId": "f" * 40}
            return 200, pr
        raise AssertionError("unexpected Azure call %s %s" % (method, path))


class Clone:
    """The lead's clone as the review sees it: a worktree at the PR's head, the integration branch's tip, the conflicts."""

    def __init__(self, worktree, base):
        self.worktree, self.base, self.conflicts, self.closed = worktree, base, [], 0

    def open(self, pr, head, folder):
        return {"worktree": self.worktree, "base": self.base, "conflicts": list(self.conflicts)}

    def close(self, folder):
        self.closed += 1


class ReviewPrTests(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-review-pr-")
        self.repo = os.path.join(self.dir, "repo")
        os.makedirs(self.repo)
        git(self.repo, "init", "-q", "-b", "main")
        git(self.repo, "config", "user.email", "t@t"); git(self.repo, "config", "user.name", "t")
        git(self.repo, "config", "core.autocrlf", "false")
        for rel in ("src/Orders.Api/Cancel/A.cs", "src/Orders.Api/Admin/B.cs", "contracts/orders.yaml", "CLAUDE.md",
                    "src/Orders.Data/Migrations/M1.cs", "src/Orders.Api/appsettings.json"):
            write(self.repo, rel, "one\n")
        git(self.repo, "add", "-A"); git(self.repo, "commit", "-qm", "base")
        self.base = git(self.repo, "rev-parse", "HEAD")
        self.boards_path = os.path.join(self.dir, "boards.json")
        with open(self.boards_path, "w", encoding="utf-8") as f:
            json.dump({"next": 2000, "items": {
                str(STORY): {"id": STORY, "rev": 1, "fields": {"System.WorkItemType": "User Story", "System.Title": "Cancel orders",
                                                               "System.State": "Active", register.FIELD_ACCEPTANCE: "AC-1 a customer cancels an open order"}},
                str(ITEM): {"id": ITEM, "rev": 4, "parent": STORY, "fields": {
                    "System.WorkItemType": "Task", "System.Title": "Cancel endpoint", "System.State": "Resolved",
                    "System.IterationPath": "Orders\\Sprint 07", register.FIELD_ACCEPTANCE: "AC-1 POST /orders/{id}/cancel answers 204",
                    "System.AssignedTo": {"id": PERSON, "uniqueName": "dev3@example.test", "displayName": "Dev Three"},
                    B.FIELD_CLAIM_PC: "dev3", B.FIELD_CLAIM_GEN: 2,
                    B.FIELD_PATHS: "src/Orders.Api/Cancel/**\ntests/Orders.Api.Tests/Cancel/**"}}}}, f)
        self.boards = B.FakeBoards(self.boards_path)
        self.head = self.commit({"src/Orders.Api/Cancel/A.cs": "one\ntwo\n"})
        self.az = FakeAzure(self.boards, self.head)
        self.api = prreview.Api(call=self.az.call)
        self.clone = Clone(self.repo, self.base)
        self.folder = os.path.join(self.dir, "lead", ".factory", "reviews", str(PR))
        self.log_path = os.path.join(self.dir, "lead", ".factory", prreview.LOG)
        self.codex = os.path.join(self.dir, "codex.exe")
        with open(self.codex, "w") as f:
            f.write("")
        self.answer = "CLEAN — no defects found."
        signed = mock.patch.object(review, "signed_in", lambda binary, run=None: True)   # never the real Codex (item 32)
        signed.start()
        self.addCleanup(signed.stop)
        self.ev = {"ok": True, "tree": TREE, "selection": {"full": True}, "counts": {"passed": 9, "failed": 0, "skipped": 0},
                   "commands": []}
        self.rechecked = []

    # ---- helpers ----

    def commit(self, changes):
        git(self.repo, "checkout", "-q", "--detach", self.base)
        for rel, text in changes.items():
            write(self.repo, rel, text)
        git(self.repo, "add", "-A"); git(self.repo, "commit", "-qm", "change")
        return git(self.repo, "rev-parse", "HEAD")

    def move_head(self, changes):
        self.head = self.commit(changes)
        self.az.prs[PR]["lastMergeSourceCommit"]["commitId"] = self.head
        self.az.iters[PR] = [{"id": 1, "sourceRefCommit": {"commitId": self.head}}]
        self.az.files[PR] = ["/" + p for p in changes]

    def runner(self, cmd, stdin, stdout, stderr, timeout):
        if self.answer is not None:
            with open(cmd[cmd.index("-o") + 1], "w", encoding="utf-8") as f:
                f.write(self.answer)
        return subprocess.CompletedProcess(cmd, 0)

    def recheck(self, pr, head):
        self.rechecked.append(head)
        return self.ev

    def prepare(self, config=CONFIG):
        return prreview.prepare(self.api, self.boards, PR, self.folder, config, self.clone, codex=self.codex, runner=self.runner)

    def findings(self, findings=(), outcome=None, head=None, **extra):
        doc = {"artifact_type": "pr-review", "schema_version": 1, "pr": PR, "head": head or self.head, "acceptance": "checked",
               "refute": "done", "findings": list(findings), "additions": [], "outcome": outcome}
        doc.update(extra)
        os.makedirs(self.folder, exist_ok=True)
        with open(os.path.join(self.folder, prreview.FINDINGS), "w", encoding="utf-8") as f:
            json.dump(doc, f)

    def apply(self, config=CONFIG, now="2026-12-13T09:00:00"):
        return prreview.apply(self.api, self.boards, PR, self.folder, config, self.clone, self.recheck, self.log_path,
                              now=lambda: now)

    def items(self):
        with open(self.boards_path, encoding="utf-8") as f:
            return json.load(f)["items"].values()

    def logged(self):
        with open(self.log_path, encoding="utf-8") as f:
            return [json.loads(l) for l in f if l.strip()]

    def assert_not_merged(self):
        self.assertEqual((self.az.actions("vote"), self.az.actions("complete")), ([], []))
        self.assertEqual(self.az.prs[PR]["status"], "active")

    @staticmethod
    def finding(verdict="confirmed", **kw):
        f = {"title": "Cancel accepts a closed order", "file": "src/Orders.Api/Cancel/A.cs", "line": 2,
             "what": "a closed order is cancelled again", "fix": "refuse with 409 when the order is closed", "source": "claude",
             "verdict": verdict, "rounds": 1}
        f.update(kw)
        return f

    # ---- green ----

    def test_a_green_pr_is_merged_after_the_comment_with_the_leads_vote(self):
        packet = self.prepare()
        self.assertEqual((packet["hunt"], packet["escalations"]), ("answered", []))
        with open(os.path.join(self.folder, "hunt-codex-prompt.txt"), encoding="utf-8") as f:
            sent = f.read()
        for needed in ("+two", "AC-1 POST /orders/{id}/cancel answers 204", "AC-1 a customer cancels an open order"):
            self.assertIn(needed, sent)
        self.findings([self.finding("refuted", why="the guard above refuses a closed order", source="codex")])
        out = self.apply()
        self.assertEqual(out["status"], "merged")
        self.assertEqual(self.rechecked, [self.head])
        kinds = [x[0] for x in self.az.log]
        self.assertEqual(kinds, ["comment", "vote", "complete"])
        self.assertEqual(self.az.log[0][1], "approved by the lead's AI: review + Codex + CHECK on tree %s" % TREE)
        self.assertEqual(self.az.log[1:], [("vote", 10), ("complete", self.head)])
        self.assertEqual(self.boards.get(ITEM)["fields"][cycle.FIELD_LANDED], "PR %d %s" % (PR, "f" * 40))
        entry = self.logged()[-1]
        self.assertEqual((entry["pr"], entry["item"], entry["status"], entry["head"]), (PR, ITEM, "merged", self.head))
        self.assertEqual(self.clone.closed, 1)

    def test_a_red_check_holds_the_pr_open_and_says_why(self):
        self.prepare()
        self.findings()
        self.ev = dict(self.ev, ok=False, commands=[{"label": "server", "exit": 1}])
        out = self.apply()
        self.assertEqual(out["status"], "held")
        self.assert_not_merged()
        self.assertIn("CHECK failed", self.az.actions("comment")[0][1])
        self.assertNotIn("approved by the lead's AI", " ".join(c[1] for c in self.az.actions("comment")))
        self.assertEqual(self.logged()[-1]["status"], "held")

    def test_no_answer_from_codex_holds_the_pr(self):
        self.answer = None
        packet = self.prepare()
        self.assertEqual(packet["hunt"], "silent")
        self.findings()
        out = self.apply()
        self.assertEqual(out["status"], "held")
        self.assertIn("hunt", out["why"])
        self.assert_not_merged()
        self.assertEqual(self.rechecked, [])

    # ---- a confirmed finding: never merged ----

    def test_a_confirmed_finding_goes_back_to_the_developer(self):
        self.prepare()
        self.findings([self.finding(), self.finding("refuted", why="covered by AC-1's test", title="Another")], outcome="back")
        out = self.apply()
        self.assertEqual(out["status"], "returned")
        self.assert_not_merged()
        self.assertEqual(self.rechecked, [])
        comments = self.az.actions("comment")
        self.assertEqual(len(comments), 1)
        self.assertEqual(comments[0][2], "/src/Orders.Api/Cancel/A.cs")
        self.assertIn("refuse with 409 when the order is closed", comments[0][1])
        item = self.boards.get(ITEM)
        self.assertEqual(item["fields"]["System.State"], "Active")
        self.assertIn("a closed order is cancelled again", item["fields"][register.FIELD_HISTORY])
        self.assertEqual(self.logged()[-1]["status"], "returned")

    def test_a_bug_outcome_files_a_bug_for_the_developer_linked_to_the_pr_and_never_merges(self):
        self.prepare()
        self.findings([self.finding(severity="2 - High")], outcome="bug")
        out = self.apply()
        self.assertEqual(out["status"], "returned")
        self.assert_not_merged()
        bugs = [i for i in self.items()
                if i["fields"].get("System.WorkItemType") == "Bug"]
        self.assertEqual(len(bugs), 1)
        f = bugs[0]["fields"]
        self.assertEqual((f["System.AssignedTo"], f["System.Tags"], f[register.FIELD_SEVERITY], bugs[0]["parent"]),
                         ("dev3@example.test", "finding", "2 - High", STORY))
        self.assertEqual(f["System.IterationPath"], "Orders\\Sprint 07")
        self.assertIn("pull request %d" % PR, f[register.FIELD_DESCRIPTION])
        self.assertEqual(len(self.az.actions("comment")), 1)

    def test_a_task_outcome_files_a_task(self):
        self.prepare()
        self.findings([self.finding()], outcome="task")
        self.assertEqual(self.apply()["status"], "returned")
        tasks = [i for i in self.items()
                 if i["fields"].get("System.WorkItemType") == "Task" and i["id"] != ITEM]
        self.assertEqual([t["fields"]["System.AssignedTo"] for t in tasks], ["dev3@example.test"])
        self.assert_not_merged()

    def test_a_confirmed_finding_without_an_outcome_is_refused_and_nothing_is_posted(self):
        self.prepare()
        self.findings([self.finding()])
        with self.assertRaises(prreview.Refused):
            self.apply()
        self.assertEqual(self.az.log, [])

    def test_the_same_head_is_returned_once(self):
        self.prepare()
        self.findings([self.finding()], outcome="back")
        self.apply()
        again = self.apply()
        self.assertTrue(again.get("again"))
        self.assertEqual(len(self.az.actions("comment")), 1)

    def test_findings_for_another_head_are_refused(self):
        self.prepare()
        self.findings(head="0" * 40)
        with self.assertRaises(prreview.Refused) as cm:
            self.apply()
        self.assertIn("review it again", str(cm.exception))
        self.assertEqual(self.az.log, [])

    def test_apply_without_the_review_packet_is_refused(self):
        self.findings()
        with self.assertRaises(prreview.Refused):
            self.apply()

    # ---- escalated: left open, commented, logged ----

    def assert_escalated(self, words):
        out = self.apply()
        self.assertEqual(out["status"], "escalated", out)
        self.assertTrue(any(words in r for r in out["escalations"]), out["escalations"])
        self.assert_not_merged()
        self.assertEqual(self.rechecked, [])
        comment = self.az.actions("comment")[-1][1]
        self.assertIn("escalated to the lead", comment)
        self.assertIn(words, comment)
        entry = self.logged()[-1]
        self.assertEqual(entry["status"], "escalated")
        self.assertIn(words, entry["why"])

    def test_an_addition_touching_the_api_contract_escalates(self):
        self.move_head({"src/Orders.Api/Cancel/A.cs": "one\ntwo\n", "contracts/orders.yaml": "one\nnew: field\n"})
        self.assertIn("contract", " ".join(self.prepare()["escalations"]))
        self.findings()
        self.assert_escalated("contract")

    def test_an_addition_touching_the_schema_escalates(self):
        self.move_head({"src/Orders.Data/Migrations/M2.cs": "m2\n"})
        self.prepare()
        self.findings()
        self.assert_escalated("schema")

    def test_an_addition_that_changes_a_permission_attribute_escalates(self):
        self.move_head({"src/Orders.Api/Admin/B.cs": "one\n[AllowAnonymous]\n"})
        self.prepare()
        self.findings()
        self.assert_escalated("permissions")

    def test_an_addition_touching_settings_exposure_escalates(self):
        self.move_head({"src/Orders.Api/appsettings.json": "{\"Cors\": \"*\"}\n"})
        self.prepare()
        self.findings()
        self.assert_escalated("exposure")

    def test_a_permission_change_inside_the_tasks_own_paths_is_the_task_and_merges(self):
        self.move_head({"src/Orders.Api/Cancel/A.cs": "one\n[Authorize(Policy = \"orders.cancel\")]\n"})
        self.prepare()
        self.findings()
        self.assertEqual(self.apply()["status"], "merged")

    def test_a_protected_path_escalates(self):
        self.move_head({"CLAUDE.md": "one\nchanged\n"})
        self.prepare()
        self.findings()
        self.assert_escalated("protected")

    def test_an_open_pr_on_the_same_paths_escalates(self):
        self.az.add_pr(OTHER_PR, ["src/Orders.Api/Cancel/A.cs"])
        self.az.add_pr(77, ["src/Orders.Api/Cancel/A.cs"], target="refs/heads/sprint/06")   # another target: no overlap
        self.prepare()
        self.findings()
        self.assert_escalated("PR %d" % OTHER_PR)
        self.assertNotIn("PR 77", self.logged()[-1]["why"])

    def test_a_merge_conflict_escalates(self):
        self.clone.conflicts = ["src/Orders.Api/Cancel/A.cs"]
        self.prepare()
        self.findings()
        self.assert_escalated("conflict")

    def test_a_disagreement_left_after_the_argue_rounds_escalates(self):
        self.prepare()
        self.findings([self.finding("disputed", rounds=2, why="Codex holds it, the refute does not")])
        self.assert_escalated("disagree")

    def test_a_disagreement_inside_the_rounds_is_argued_again_not_decided(self):
        self.prepare()
        self.findings([self.finding("disputed", rounds=1)])
        with self.assertRaises(prreview.Refused) as cm:
            self.apply()
        self.assertIn("argue", str(cm.exception))
        self.assertEqual(self.az.log, [])

    def test_the_round_limit_comes_from_factory_json(self):
        self.prepare()
        self.findings([self.finding("disputed", rounds=2)])
        config = dict(CONFIG, review={"argue_rounds": 3})
        with self.assertRaises(prreview.Refused):
            self.apply(config=config)

    # ---- not a task PR ----

    def test_the_release_pr_into_a_main_branch_is_refused(self):
        self.az.prs[PR]["targetRefName"] = "refs/heads/main"
        for step in (self.prepare, self.apply):
            with self.subTest(step=step.__name__):
                with self.assertRaises(prreview.Refused) as cm:
                    step()
                self.assertIn("release", str(cm.exception))
        self.assertEqual(self.az.log, [])

    def test_a_pr_into_a_branch_that_is_not_the_integration_branch_is_refused(self):
        self.az.prs[PR]["targetRefName"] = "refs/heads/hotfix/1"
        with self.assertRaises(prreview.Refused):
            self.prepare()

    # ---- the daily summary ----

    def test_the_summary_prints_merged_returned_and_escalated_one_line_each(self):
        entries = [{"at": "2026-12-10T10:00:00", "pr": 30, "item": 1100, "head": "a" * 40, "status": "merged", "why": "old"},
                   {"at": "2026-12-13T09:00:00", "pr": 41, "item": 1212, "head": "a" * 40, "status": "merged",
                    "why": "review + Codex + CHECK on tree cccccccccccc"},
                   {"at": "2026-12-13T09:10:00", "pr": 43, "item": 1214, "head": "b" * 40, "status": "returned",
                    "why": "1 confirmed finding: Cancel accepts a closed order"},
                   {"at": "2026-12-13T09:20:00", "pr": 44, "item": 1215, "head": "d" * 40, "status": "escalated",
                    "why": "contract: contracts/orders.yaml"}]
        os.makedirs(os.path.dirname(self.log_path))
        with open(self.log_path, "w", encoding="utf-8") as f:
            f.write("".join(json.dumps(e) + "\n" for e in entries))
        lines = prreview.summary(self.log_path, since="2026-12-13")
        self.assertEqual(len(lines), 3)
        self.assertTrue(lines[0].startswith("2026-12-13 09:00 merged PR 41 AB#1212"))
        self.assertIn("returned PR 43 AB#1214 — 1 confirmed finding", lines[1])
        self.assertIn("escalated PR 44 AB#1215 — contract: contracts/orders.yaml", lines[2])
        self.assertEqual(len(prreview.summary(self.log_path, since="2026-12-01")), 4)

    def test_the_summary_from_the_command_line_reads_the_lead_pcs_log(self):
        from factory import __main__ as M
        pcs = os.path.join(self.dir, "pcs")
        log = os.path.join(pcs, "lead", ".factory", prreview.LOG)
        os.makedirs(os.path.dirname(log))
        with open(log, "w", encoding="utf-8") as f:
            f.write(json.dumps({"at": "2026-12-13T09:00:00", "pr": 41, "item": 1212, "head": "a" * 40, "status": "merged",
                                "why": "green"}) + "\n")
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = M.main(["--pcs", pcs, "review-pr", "--summary", "--pc", "lead", "--since", "2026-12-13"])
        self.assertEqual(code, 0)
        self.assertIn("merged PR 41 AB#1212 — green", out.getvalue())

    def test_the_merge_path_is_the_same_as_factory_merge(self):
        calls = []
        real = cycle.merge

        def spy(api, boards, pr_id, recheck=None, lead_merge=None):
            calls.append(pr_id)
            return real(api, boards, pr_id, recheck=recheck, lead_merge=lead_merge)
        self.prepare()
        self.findings()
        cycle.merge = spy
        try:
            self.apply()
        finally:
            cycle.merge = real
        self.assertEqual(calls, [PR])


if __name__ == "__main__":
    unittest.main()
