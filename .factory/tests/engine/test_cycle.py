"""The lead-only cycle: request, publish with an assignee, start's dependency rule, finish's report rule, merge's landed mark."""
import json
import os
import unittest
from unittest import mock

from _util import tempdir

from factory import boards as B
from factory import cycle, publish

SPEC = """# Cancel an order

## Story
Read 2026-12-10: "Customers should be able to cancel an order before it ships."

## Acceptance
- AC-1 A placed order is cancelled by its customer.

## Scenarios
@AC-1
Scenario: Cancel a placed order
  Given a placed order
  When its customer cancels it
  Then it is cancelled

## Paths
- src/Orders.Api/**

## Non-goals
Refunds.

## Reuse
Searched the order service; the ship transition is the model.

## Tests
The API's tests.

## Risks
none
"""


class Api:
    """The PR and its items, as data; lead_merge stands in for gatekeeper.lead_merge (its own tests: test_gatekeeper)."""

    def __init__(self, completes=True):
        self.merges, self.completes = [], completes
        self.state = "active"

    def pr(self, pr_id):
        commit = {"commitId": "c" * 40} if self.state == "completed" else None
        return {"pullRequestId": pr_id, "status": self.state, "repository": {"id": "repo"}, "lastMergeCommit": commit}

    def lead_merge(self, api, pr_id, recheck):
        self.merges.append(pr_id)
        if not self.completes:
            raise cycle.gatekeeper.Refused("CHECK failed on the PR's head")
        self.state = "completed"
        return {"head": "a" * 40}

    def pr_work_items(self, repo, pr_id):
        return self.items


class CycleTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempdir(self)
        self.boards = B.FakeBoards(os.path.join(self.dir, "boards.json"))

    def write(self, name, text):
        path = os.path.join(self.dir, name)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def test_a_request_is_filed_as_received_and_found_again_by_its_title(self):
        raw = self.write("mail.txt", "Subject: Cancel orders\n\nCustomers want to cancel before it ships. Staff too.\n")
        first = cycle.file_request(self.boards, raw)
        self.assertEqual((first["action"], first["spec"]), ("created", False))
        item = self.boards.get(first["request"])
        self.assertEqual(item["fields"]["System.Title"], "Cancel orders")
        self.assertIn("Staff too.", item["fields"]["System.Description"])
        self.assertEqual(cycle.file_request(self.boards, raw)["action"], "unchanged")

    def test_the_clarified_spec_goes_on_the_request_only_when_it_passes_spec_check(self):
        raw = self.write("mail.txt", "Cancel orders\n")
        cycle.file_request(self.boards, raw)
        bad = self.write("bad.md", SPEC.replace("## Risks\nnone\n", "## Risks\n[NEEDS CLARIFICATION: who may cancel]\n"))
        with self.assertRaises(cycle.Refused):
            cycle.file_request(self.boards, raw, spec_path=bad)
        good = cycle.file_request(self.boards, raw, spec_path=self.write("spec.md", SPEC))
        self.assertEqual((good["action"], good["spec"]), ("updated", True))
        self.assertIn("AC-1", self.boards.get(good["request"])["fields"]["Microsoft.VSTS.Common.AcceptanceCriteria"])

    def test_boards_rewriting_spaces_and_tags_is_not_a_change(self):
        stored = "<div>The request as received, not reviewed: </div><pre>Subject: a \n\nb</pre>"
        self.assertTrue(cycle.same_text(stored, "<p>The request as received, not reviewed:</p><pre>Subject: a\n\nb</pre>"))
        self.assertFalse(cycle.same_text(stored, "<p>The request as received, not reviewed:</p><pre>Subject: a\n\nc</pre>"))

    def test_a_request_holding_a_secret_is_refused_before_anything_is_written(self):
        raw = self.write("mail.txt", "Cancel orders\npassword=Hunter2Hunter2Hunter2\n")
        with self.assertRaises(cycle.Refused):
            cycle.file_request(self.boards, raw)
        self.assertEqual(self.boards.find("User Story", "Cancel orders"), [])

    def split(self, parent, **extra):
        s = {"feature": parent, "iteration": "P\\Sprint 07", "assigned_to": "dev1@example.test", "state": "Ready", "tasks": [
            {"key": "DB", "title": "DB", "acceptance": "a", "paths": ["src/Orders.Data/**"], "dependency_kind": "none"},
            {"key": "API", "title": "API", "acceptance": "a", "paths": ["src/Orders.Api/**"], "dependency_kind": "data",
             "depends_on": ["DB"], "assigned_to": "dev2@example.test"},
            {"key": "UI", "title": "UI", "acceptance": "a", "paths": ["storefront/**"], "dependency_kind": "contract",
             "depends_on": ["API"]}]}
        s.update(extra)
        return s

    def test_publish_assigns_each_task_and_publishes_it_ready_and_a_republish_changes_nothing(self):
        parent = self.boards.create("User Story", {"System.Title": "Cancel orders"})["id"]
        made = publish.publish(self.boards, self.split(parent))
        api = self.boards.get(made["API"]["id"])["fields"]
        self.assertEqual((api["System.State"], api["System.AssignedTo"]), ("Ready", "dev2@example.test"))
        self.assertEqual(self.boards.get(made["DB"]["id"])["fields"]["System.AssignedTo"], "dev1@example.test")
        self.boards.update(made["DB"]["id"], {"System.AssignedTo": {"uniqueName": "DEV1@example.test"}}, self.boards.get(made["DB"]["id"])["rev"])
        again = publish.publish(self.boards, self.split(parent))
        self.assertEqual({v["action"] for v in again.values()}, {"reused"})

    def test_a_task_waits_for_a_data_dependency_to_land_but_a_contract_dependency_does_not_wait(self):
        parent = self.boards.create("User Story", {"System.Title": "Cancel orders"})["id"]
        made = publish.publish(self.boards, self.split(parent))
        api, ui = self.boards.get(made["API"]["id"]), self.boards.get(made["UI"]["id"])
        self.assertEqual(cycle.dependencies(api), ("data", ["DB"]))
        self.assertEqual(cycle.unlanded(self.boards, api), ["DB (item %s)" % made["DB"]["id"]])
        self.assertEqual(cycle.unlanded(self.boards, ui), [])
        with self.assertRaises(cycle.Refused) as refused:
            cycle.start(self.boards, api["id"], "dev2", self.dir, self.dir, "fake:" + self.boards.path, base="origin/sprint/01")
        self.assertIn("waits for DB", str(refused.exception))
        with self.assertRaises(cycle.Refused) as unfetched:   # no dependency: the base is still fetched before the claim
            cycle.start(self.boards, ui["id"], "dev2", self.dir, self.dir, "fake:" + self.boards.path, base="origin/sprint/01")
        self.assertIn("nothing was claimed", str(unfetched.exception))
        self.assertIsNone(self.boards.get(ui["id"])["fields"].get(B.FIELD_CLAIM_PC))
        self.assertIsNone(self.boards.get(api["id"])["fields"].get(B.FIELD_CLAIM_PC))
        db = self.boards.get(made["DB"]["id"])
        self.boards.update(db["id"], {cycle.FIELD_LANDED: "PR 1 " + "a" * 40}, db["rev"])
        self.assertEqual(cycle.unlanded(self.boards, api), [])

    def binding(self, wt):
        return {"item": 1, "generation": 1, "pc": "dev1", "profile": "coder", "class": "W", "worktree": wt, "paths": [],
                "state_dir": os.path.join(self.dir, "state"), "boards": "fake:" + self.boards.path, "base_sha": "b" * 40}

    def test_finish_is_refused_without_the_developers_report(self):
        wt = os.path.join(self.dir, "wt")
        os.makedirs(os.path.join(wt, ".verify"))
        bpath = self.write("binding.json", json.dumps(self.binding(wt)))
        ran = []
        with self.assertRaises(cycle.Refused) as refused:
            cycle.finish(bpath, Api(), self.boards, run_verify=lambda *a: ran.append(a))
        self.assertIn("report.md", str(refused.exception))
        self.assertEqual(ran, [])

    def test_resume_takes_the_task_into_this_session_and_starts_nothing(self):
        # Item 31: no session is started for a task; resume checks the binding and the claim and prints where the work is.
        wt = os.path.join(self.dir, "wt")
        os.makedirs(wt)
        bpath = self.write("binding.json", json.dumps(self.binding(wt)))
        env = {k: v for k, v in os.environ.items() if k != cycle.BND.SESSION_ENV}
        with mock.patch.dict(os.environ, env, clear=True):
            out = cycle.resume(bpath, confirm=lambda boards, b: None)
            self.assertEqual((out["worktree"], out["binding"]), (wt, bpath))
            self.assertIn("no Claude Code session id", out["session"])
            with self.assertRaises(cycle.Refused) as lost:
                cycle.resume(bpath, confirm=lambda boards, b: "item 1 is now claimed by dev2")
            self.assertIn("claimed by dev2", str(lost.exception))
            cycle.BND.revoke(cycle.BND.load(bpath), "the lead stopped it")
            with self.assertRaises(cycle.Refused) as revoked:
                cycle.resume(bpath, confirm=lambda boards, b: None)
            self.assertIn("revoked", str(revoked.exception))
            with self.assertRaises(cycle.Refused) as missing:
                cycle.resume(os.path.join(self.dir, "none.json"), confirm=lambda boards, b: None)
            self.assertIn("factory start", str(missing.exception))

    def test_find_claude_refuses_a_missing_broken_or_old_binary(self):
        L = cycle.launcher

        class Out:
            def __init__(self, text):
                self.stdout = text
        with mock.patch.dict(os.environ, {L.CLAUDE_ENV: ""}):
            self.assertEqual(L.find_claude(which=lambda n: "C:/c.exe", run=lambda *a, **k: Out("2.1.340 (Claude Code)")),
                             ("C:/c.exe", (2, 1, 340)))
            for which, text in ((lambda n: None, ""), (lambda n: "C:/c.exe", "claude native binary not installed"),
                                (lambda n: "C:/c.exe", "2.1.327 (Claude Code)")):
                with self.assertRaises(L.LaunchRefused):
                    L.find_claude(which=which, run=lambda *a, **k: Out(text))
        with mock.patch.dict(os.environ, {L.CLAUDE_ENV: os.path.join(self.dir, "missing.exe")}), self.assertRaises(L.LaunchRefused):
            L.find_claude(which=lambda n: "C:/c.exe", run=lambda *a, **k: Out("2.1.340"))

        class Failed(Out):
            returncode = 1
        with mock.patch.dict(os.environ, {L.CLAUDE_ENV: ""}), self.assertRaises(L.LaunchRefused) as failed:
            L.find_claude(which=lambda n: "C:/c.exe", run=lambda *a, **k: Failed("2.1.340 (Claude Code)"))
        self.assertIn("exited 1", str(failed.exception))
        with self.assertRaises(L.LaunchRefused):          # a named binary is probed too, never trusted on its name
            L.find_claude(which=lambda n: None, run=lambda *a, **k: Out("2.1.340"), explicit=os.path.join(self.dir, "named.exe"))

    def test_finish_stops_on_a_failed_verify_before_any_push(self):
        wt = os.path.join(self.dir, "wt")
        os.makedirs(os.path.join(wt, ".verify"))
        self.write(os.path.join("wt", ".verify", "report.md"), "RESULT: x\n")
        bpath = self.write("binding.json", json.dumps(self.binding(wt)))
        pushed = []
        failed = {"ok": False, "tree": "t" * 40, "base": "b" * 40, "factory_release": "x", "commands": [],
                  "selection": {"tests": [], "client": [], "full": False}}
        with self.assertRaises(cycle.Refused):
            cycle.finish(bpath, Api(), self.boards, run_verify=lambda *a: failed, push=pushed.append, base_now=lambda b: b["base_sha"])
        self.assertEqual(pushed, [])

    def test_finish_is_refused_when_the_target_moved_and_nothing_is_verified_or_pushed(self):
        wt = os.path.join(self.dir, "wt")
        os.makedirs(os.path.join(wt, ".verify"))
        self.write(os.path.join("wt", ".verify", "report.md"), "RESULT: x\n")
        bpath = self.write("binding.json", json.dumps(self.binding(wt)))
        ran, pushed = [], []

        def moved(b):
            raise cycle.Refused("origin/main moved since this task started (now cccccccccccc)")
        with self.assertRaises(cycle.Refused) as refused:
            cycle.finish(bpath, Api(), self.boards, run_verify=lambda *a: ran.append(a), push=pushed.append, base_now=moved)
        self.assertIn("moved", str(refused.exception))
        self.assertEqual((ran, pushed), ([], []))

    def test_a_closed_dependency_without_a_receipt_or_off_this_base_still_waits(self):
        parent = self.boards.create("User Story", {"System.Title": "Cancel orders"})["id"]
        made = publish.publish(self.boards, self.split(parent))
        api = self.boards.get(made["API"]["id"])
        db = self.boards.get(made["DB"]["id"])
        self.boards.update(db["id"], {"System.State": "Closed"}, db["rev"])
        self.assertIn("closed without a landing receipt", cycle.unlanded(self.boards, api)[0])
        db = self.boards.get(made["DB"]["id"])
        self.boards.update(db["id"], {cycle.FIELD_LANDED: "PR 7 abc"}, db["rev"])      # a loose receipt is no receipt
        self.assertIn("closed without a landing receipt", cycle.unlanded(self.boards, api, reachable=lambda sha: True)[0])
        full = "abcdef12" * 5
        db = self.boards.get(made["DB"]["id"])
        self.boards.update(db["id"], {cycle.FIELD_LANDED: "PR 7 " + full}, db["rev"])
        self.assertIn("PR 7 is not on this base", cycle.unlanded(self.boards, api, reachable=lambda sha: False)[0])
        self.assertEqual(cycle.unlanded(self.boards, api, reachable=lambda sha: sha == full), [])

    def test_a_failed_fetch_refuses_before_any_claim_and_a_null_landed_commit_marks_nothing(self):
        class R:
            def __init__(self, code, out=""):
                self.returncode, self.stdout = code, out
        calls = []

        def no_network(cmd, **k):
            calls.append(cmd[3])
            return R(128)
        with self.assertRaises(cycle.Refused) as refused:
            cycle._on_base(self.dir, "origin/main", run=no_network)("a" * 40)
        self.assertIn("nothing was claimed", str(refused.exception))
        self.assertEqual(calls, ["fetch"])

        def pinned(cmd, **k):
            calls.append(cmd[3])
            return R(0, "f" * 40 + "\n") if cmd[3] == "rev-parse" else R(0 if cmd[3] == "fetch" or cmd[-1] == "f" * 40 else 1)
        calls.clear()
        reachable = cycle._on_base(self.dir, "origin/main", run=pinned)
        self.assertTrue(reachable("a" * 12)); self.assertTrue(reachable("b" * 40))
        self.assertEqual(calls.count("fetch"), 1)                 # fetched once, then pinned
        item = self.boards.create("Task", {"System.Title": "DB"})
        api = Api()
        api.items = [item["id"]]
        api.state = "completed"
        api.pr = lambda pr_id: {"pullRequestId": pr_id, "status": "completed", "repository": {"id": "repo"},
                                "lastMergeCommit": {"commitId": None}}
        with self.assertRaises(cycle.Refused) as none:
            cycle.merge(api, self.boards, 5)
        self.assertIn("no landed commit", str(none.exception))
        self.assertNotIn(cycle.FIELD_LANDED, self.boards.get(item["id"])["fields"])
        for odd in ("a" * 40, ["a" * 40], {"commitId": 7}):          # not an object, or no text id: refused, not a crash
            api.pr = lambda pr_id, odd=odd: {"pullRequestId": pr_id, "status": "completed", "repository": {"id": "repo"},
                                             "lastMergeCommit": odd}
            with self.assertRaises(cycle.Refused):
                cycle.merge(api, self.boards, 5)

    def test_merge_again_on_a_completed_pr_repairs_the_item_boards_failed_to_mark(self):
        one = self.boards.create("Task", {"System.Title": "DB"})
        two = self.boards.create("Task", {"System.Title": "API"})
        api = Api()
        api.items = [one["id"], two["id"]]
        real, failing = self.boards.update, {two["id"]}

        def flaky(item_id, fields, rev):
            if item_id in failing:
                failing.discard(item_id)
                raise RuntimeError("Boards timed out")
            return real(item_id, fields, rev)
        with mock.patch.object(self.boards, "update", flaky):
            with self.assertRaises(cycle.Refused) as half:
                cycle.merge(api, self.boards, 5, lead_merge=api.lead_merge)
            self.assertIn("not marked landed: %s" % two["id"], str(half.exception))
            self.assertEqual(self.boards.get(one["id"])["fields"][cycle.FIELD_LANDED], "PR 5 " + "c" * 40)
            self.assertNotIn(cycle.FIELD_LANDED, self.boards.get(two["id"])["fields"])
            merges = list(api.merges)
            result = cycle.merge(api, self.boards, 5, lead_merge=api.lead_merge)
        self.assertEqual((api.merges, sorted(result["landed"])), (merges, sorted([one["id"], two["id"]])))
        self.assertEqual(self.boards.get(two["id"])["fields"][cycle.FIELD_LANDED], "PR 5 " + "c" * 40)

    def test_merge_runs_the_leads_merge_and_marks_the_prs_items_landed(self):
        item = self.boards.create("Task", {"System.Title": "DB"})
        api = Api()
        api.items = [item["id"]]
        result = cycle.merge(api, self.boards, 5, lead_merge=api.lead_merge)
        self.assertEqual((api.merges, result["status"], result["landed"]), ([5], "completed", [item["id"]]))
        self.assertEqual(self.boards.get(item["id"])["fields"][cycle.FIELD_LANDED], "PR 5 " + "c" * 40)

    def test_a_refused_merge_marks_nothing(self):
        item = self.boards.create("Task", {"System.Title": "DB"})
        api = Api(completes=False)
        api.items = [item["id"]]
        with self.assertRaises(cycle.gatekeeper.Refused):
            cycle.merge(api, self.boards, 5, lead_merge=api.lead_merge)
        self.assertNotIn(cycle.FIELD_LANDED, self.boards.get(item["id"])["fields"])


if __name__ == "__main__":
    unittest.main()
