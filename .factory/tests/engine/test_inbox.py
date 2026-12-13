"""factory inbox: what waits for the caller, per role, over fake Boards and a stand-in Azure; read only, never repeated."""
import contextlib
import datetime
import io
import json
import os
import re
import subprocess
import sys
import unittest
from unittest import mock

import _util
from factory import boards as B
from factory import cycle, inbox

DEV, LEAD, OTHER = "dev-id", "lead-id", "other-id"
SPRINT = "p\\Sprint 02"
NOW = datetime.datetime(2026, 12, 13, 9, 0, 0)
HEAD = "c" * 40
RECEIPT = "PR 5 " + "d" * 40
PEOPLE = {DEV: ("Dev One", "dev1@example.test"), LEAD: ("The Lead", "lead@example.test"), OTHER: ("Dev Two", "dev2@example.test")}


def person(pid):
    name, mail = PEOPLE[pid]
    return {"id": pid, "displayName": name, "uniqueName": mail}


def assigned(pid):
    name, mail = PEOPLE[pid]
    return "%s <%s>" % (name, mail)


def pr(pr_id, creator=DEV, source="refs/heads/task/3301-x", target="refs/heads/sprint/02", votes=(), draft=False,
       merge_status="succeeded", head=HEAD, title=None):
    return {"pullRequestId": pr_id, "title": title or "AB#3301 the change", "status": "active", "isDraft": draft,
            "createdBy": person(creator), "sourceRefName": source, "targetRefName": target, "mergeStatus": merge_status,
            "repository": {"id": "rid", "name": "shop"}, "lastMergeSourceCommit": {"commitId": head},
            "reviewers": [dict(person(pid), vote=v) for pid, v in votes]}


def thread(tid, author, status="active", comment_id=1, kind="text"):
    return {"id": tid, "status": status, "isDeleted": False,
            "comments": [{"id": comment_id, "author": person(author), "commentType": kind, "content": "fix this"}]}


class FakeAzure:
    """Answers the reads inbox makes; any write fails the test (inbox is read only). The WIQL answer is every item of the
    asked types, so the module's own filters (assignee, state, sprint, tags) are what the tests prove."""

    def __init__(self, bpath, me=DEV, prs=(), threads=None, pr_items=None, comments=None, policies=()):
        self.bpath, self.me = bpath, me
        self.prs = list(prs)
        self.threads = threads or {}
        self.pr_items = pr_items or {}
        self.comments = comments or {}
        self.policies = list(policies)
        self.calls = []

    def __call__(self, method, path, body=None, org_level=False, version=None, **kw):
        self.calls.append((method, path))
        if method != "GET" and path != "wit/wiql":
            raise AssertionError("inbox wrote: %s %s" % (method, path))
        if path == "connectionData":
            name, mail = PEOPLE[self.me]
            return 200, {"authenticatedUser": {"id": self.me, "providerDisplayName": name,
                                               "properties": {"Account": {"$value": mail}}}}
        if path == "wit/wiql":
            with open(self.bpath, encoding="utf-8") as f:
                items = json.load(f)["items"].values()
            q = body["query"]
            return 200, {"workItems": [{"id": i["id"]} for i in items
                                       if "'%s'" % i["fields"].get("System.WorkItemType") in q]}
        if path.startswith("git/pullrequests"):
            creator = re.search(r"searchCriteria\.creatorId=([\w-]+)", path)
            return 200, {"value": [p for p in self.prs if not creator or p["createdBy"]["id"] == creator.group(1)]}
        m = re.match(r"git/repositories/rid/pullRequests/(\d+)/(threads|workitems)", path)
        if m:
            n = int(m.group(1))
            if m.group(2) == "threads":
                return 200, {"value": self.threads.get(n, [])}
            return 200, {"value": [{"id": str(i)} for i in self.pr_items.get(n, [])]}
        m = re.match(r"wit/workItems/(\d+)/comments", path)
        if m:
            return 200, {"comments": self.comments.get(int(m.group(1)), [])}
        if path == "policy/configurations":
            return 200, {"value": self.policies}
        return 404, {"message": "not found"}


class Base(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self)
        self.bpath = os.path.join(self.dir, "boards.json")
        self.boards = B.FakeBoards(self.bpath)
        with open(self.bpath, encoding="utf-8") as f:
            data = json.load(f)
        data["current_iteration"] = SPRINT
        with open(self.bpath, "w", encoding="utf-8") as f:
            json.dump(data, f)
        self.root = os.path.join(self.dir, "product")
        os.makedirs(self.root)
        with open(os.path.join(self.root, "factory.json"), "w", encoding="utf-8") as f:
            json.dump({"branches": {"integration": "sprint/{sprint}"}, "release": {"targets": ["main"]}}, f)
        self.lead_row("Nadia, the team lead")
        self.pcs = os.path.join(self.dir, "pcs")
        self.story = self.boards.create("User Story", {"System.Title": "Cancel an order", "System.IterationPath": SPRINT,
                                                       "Microsoft.VSTS.Common.AcceptanceCriteria": "AC-1"})["id"]

    def lead_row(self, text):
        # the values are .factory/PROJECT-VALUES.md; CLAUDE.md keeps only its pointer and the Answer language row
        os.makedirs(os.path.join(self.root, ".factory"), exist_ok=True)
        with open(os.path.join(self.root, ".factory", "PROJECT-VALUES.md"), "w", encoding="utf-8") as f:
            f.write("# Project values\nThe rules cite each row by its name: «Project values: <row>».\n\n"
                    "| Value | What the project writes here |\n|---|---|\n| Lead | %s |\n| Answer language | English |\n" % text)
        with open(os.path.join(self.root, "CLAUDE.md"), "w", encoding="utf-8") as f:
            f.write("# Rules\n\n## Project values\nProject values: `.factory/PROJECT-VALUES.md`; a rule names the row it needs; "
                    "read that row then.\n\n| Value | What the project writes here |\n|---|---|\n| Answer language | English |\n"
                    "\n## Words\n")

    def task(self, title, state="Ready", who=DEV, sprint=SPRINT, key=None, depends=None, **fields):
        f = {"System.Title": title, "System.State": state, "System.AssignedTo": assigned(who), "System.IterationPath": sprint}
        if key:
            f[B.FIELD_KEY] = key
        if depends:
            f["System.Description"] = "<p>Dependency: code on %s</p>" % depends
        f.update(fields)
        return self.boards.create("Task", f, parent_id=self.story)["id"]

    def collect(self, azure, **kw):
        kw.setdefault("pc", "dev1")
        kw.setdefault("repo", "C:/src/shop")
        return inbox.collect(self.boards, azure, self.root, now=NOW, **kw)


class DeveloperTests(Base):
    def test_a_ready_task_of_mine_in_this_sprint_is_startable_with_its_command(self):
        mine = self.task("Add the cancel button")
        self.task("Someone else's", who=OTHER)
        self.task("Next sprint", sprint="p\\Sprint 03")
        self.task("Done", state="Closed")
        out = self.collect(FakeAzure(self.bpath))
        self.assertEqual(out["role"], "developer")
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("start", mine)])
        self.assertEqual(out["items"][0]["next"], "factory start %d --repo C:/src/shop" % mine)

    def test_without_a_repo_the_start_command_names_the_clone_to_fill_in(self):
        mine = self.task("Add the cancel button", state="New")
        out = self.collect(FakeAzure(self.bpath), repo=None)
        self.assertEqual(out["items"][0]["next"], "factory start %d --repo <clone>" % mine)

    def test_a_task_waiting_for_an_unlanded_dependency_is_never_startable(self):
        first = self.task("The contract", key="T1", who=OTHER, state="Active")
        second = self.task("The screen", key="T2", depends="T1")
        out = self.collect(FakeAzure(self.bpath))
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("waits", second)])
        self.assertIn("waits for T1", out["items"][0]["why"])
        self.assertNotIn("factory start", out["items"][0]["next"])
        item = self.boards.get(first)
        self.boards.update(first, {cycle.FIELD_LANDED: RECEIPT}, item["rev"])
        out = self.collect(FakeAzure(self.bpath))
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("start", second)])

    def test_a_task_closed_by_hand_is_not_landed_so_its_dependant_still_waits(self):
        self.task("The contract", key="T1", who=OTHER, state="Closed")
        second = self.task("The screen", key="T2", depends="T1")
        self.assertEqual([e["kind"] for e in self.collect(FakeAzure(self.bpath))["items"] if e["id"] == second], ["waits"])

    def test_an_active_task_with_a_new_note_from_the_lead_is_returned(self):
        back = self.task("Returned", state="Active")
        mine = self.task("My own note", state="Active")
        landed = self.task("Landed", state="Active", **{cycle.FIELD_LANDED: RECEIPT})
        note = lambda cid, who: [{"id": cid, "text": "<p>the total is wrong</p>", "createdBy": person(who)}]
        azure = FakeAzure(self.bpath, comments={back: note(7, LEAD), mine: note(8, DEV), landed: note(9, LEAD)})
        out = self.collect(azure)
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("returned", back)])
        self.assertIn("The Lead", out["items"][0]["why"])
        self.assertIn("the total is wrong", out["items"][0]["why"])
        self.assertEqual(out["items"][0]["next"], "factory resume %d" % back)

    def test_my_pr_into_the_sprint_with_review_comments_or_a_vote_is_listed(self):
        prs = [pr(262, votes=[(LEAD, -5)]), pr(263, source="refs/heads/task/3302-y"), pr(264, target="refs/heads/main"),
               pr(265, creator=OTHER, votes=[(LEAD, -10)])]
        azure = FakeAzure(self.bpath, prs=prs, threads={262: [thread(1, LEAD), thread(2, DEV)], 263: [thread(3, LEAD, "fixed")],
                                                        264: [thread(4, LEAD)]},
                          pr_items={262: [3301]})
        out = self.collect(azure)
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("review", 262)])
        why = out["items"][0]["why"]
        self.assertIn("1 open review comment", why)
        self.assertIn("The Lead: waiting for the author", why)
        self.assertEqual(out["items"][0]["next"], "factory resume 3301")

    def test_an_approved_pr_tells_the_developer_the_lead_merges_it(self):
        azure = FakeAzure(self.bpath, prs=[pr(270, votes=[(LEAD, 10)])], pr_items={270: [3301]})
        e = self.collect(azure)["items"][0]
        self.assertEqual((e["kind"], e["id"]), ("review", 270))
        self.assertIn("approved", e["why"])
        self.assertEqual(e["next"], "factory inbox")

    def test_order_startable_first_then_returned_review_and_waiting(self):
        waits = self.task("Waits", key="T2", depends="T9")
        start = self.task("Start")
        back = self.task("Back", state="Active")
        azure = FakeAzure(self.bpath, prs=[pr(262, votes=[(LEAD, -5)])], pr_items={262: [back]},
                          comments={back: [{"id": 1, "text": "x", "createdBy": person(LEAD)}]})
        self.assertEqual([(e["kind"], e["id"]) for e in self.collect(azure)["items"]],
                         [("start", start), ("returned", back), ("review", 262), ("waits", waits)])


class LeadTests(Base):
    def setUp(self):
        super().setUp()
        self.lead_row("The Lead (lead@example.test) approves every merge")

    def lead_azure(self, **kw):
        return FakeAzure(self.bpath, me=LEAD, **kw)

    def test_the_lead_is_who_the_values_file_names(self):
        self.assertEqual(self.collect(self.lead_azure())["role"], "lead")
        self.lead_row("Nadia, the team lead")
        self.assertEqual(self.collect(self.lead_azure())["role"], "developer")

    def test_no_values_file_names_no_lead(self):
        os.remove(os.path.join(self.root, ".factory", "PROJECT-VALUES.md"))
        self.assertEqual(self.collect(self.lead_azure())["role"], "developer")

    def test_the_lead_is_the_required_reviewer_init_set(self):
        self.lead_row("Nadia, the team lead")
        policy = {"isEnabled": True, "type": {"id": inbox.PI.POLICY_TYPES["Required reviewers"]},
                  "settings": {"requiredReviewerIds": [LEAD], "scope": [{"refName": "refs/heads/sprint/", "matchKind": "Prefix"}]}}
        self.assertEqual(self.collect(self.lead_azure(policies=[policy]))["role"], "lead")
        self.assertEqual(self.collect(FakeAzure(self.bpath, policies=[policy]))["role"], "developer")

    def test_the_role_can_be_given(self):
        self.assertEqual(self.collect(self.lead_azure(), role="developer")["role"], "developer")
        self.assertEqual(self.collect(FakeAzure(self.bpath), role="lead")["role"], "lead")

    def test_prs_into_the_sprint_wait_for_factory_merge(self):
        prs = [pr(262), pr(263, draft=True), pr(264, votes=[(LEAD, -5)]), pr(265, target="refs/heads/main"),
               pr(266, source="refs/heads/main", title="Sync main into sprint/02"), pr(267, merge_status="conflicts")]
        out = self.collect(self.lead_azure(prs=prs))
        merges = [e for e in out["items"] if e["kind"] == "merge"]
        self.assertEqual([e["id"] for e in merges], [262, 267])
        self.assertEqual(merges[0]["next"], "factory merge 262")
        self.assertIn("Dev One", merges[0]["why"])
        self.assertIn("conflicts", merges[1]["why"])

    def test_the_hook_lists_the_leads_prs_ready_for_review(self):
        prs = [pr(262), pr(263, draft=True), pr(266, source="refs/heads/main")]
        ready = inbox.lead_prs_ready(self.lead_azure(prs=prs), LEAD, self.root)
        self.assertEqual([p["pullRequestId"] for p in ready], [262])

    def test_the_sync_pr_waits_for_factory_sync_pr(self):
        out = self.collect(self.lead_azure(prs=[pr(266, source="refs/heads/main")]))
        self.assertEqual([(e["kind"], e["id"], e["next"]) for e in out["items"]], [("sync", 266, "factory sync-pr 02")])

    def test_a_request_without_a_spec_is_new(self):
        new = self.boards.create("User Story", {"System.Title": "Refunds", "System.Tags": "request"})["id"]
        self.boards.create("User Story", {"System.Title": "Clarified", "System.Tags": "request",
                                          "Microsoft.VSTS.Common.AcceptanceCriteria": "<p>AC-1</p>"})
        self.boards.create("User Story", {"System.Title": "Untagged"})
        out = self.collect(self.lead_azure())
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("request", new)])
        self.assertIn("--spec", out["items"][0]["next"])

    def test_an_active_task_unchanged_for_days_is_stale(self):
        old = (NOW - datetime.timedelta(days=4)).strftime("%Y-%m-%dT%H:%M:%S.123Z")
        fresh = (NOW - datetime.timedelta(days=1)).strftime("%Y-%m-%dT%H:%M:%SZ")
        stale = self.task("Stuck", state="Active", **{"System.ChangedDate": old})
        self.task("Moving", state="Active", **{"System.ChangedDate": fresh})
        self.task("Landed", state="Active", **{"System.ChangedDate": old, cycle.FIELD_LANDED: RECEIPT})
        out = self.collect(self.lead_azure())
        self.assertEqual([(e["kind"], e["id"]) for e in out["items"]], [("stale", stale)])
        self.assertIn("4 days", out["items"][0]["why"])
        self.assertIn("Dev One", out["items"][0]["why"])
        self.assertEqual(out["items"][0]["next"], "factory show %d" % stale)
        self.assertEqual(self.collect(self.lead_azure(), days=5)["items"], [])

    def test_no_plan_ever_waits_for_the_lead(self):
        self.task("Planned", state="Active", **{"System.Tags": "plan"})
        kinds = {e["kind"] for e in self.collect(self.lead_azure(prs=[pr(262)]))["items"]}
        self.assertFalse(any("plan" in k for k in kinds))

    def test_inbox_only_reads(self):
        azure = self.lead_azure(prs=[pr(262), pr(266, source="refs/heads/main")])
        self.collect(azure)
        self.assertTrue(all(m == "GET" or p == "wit/wiql" for m, p in azure.calls))


class SeenTests(Base):
    def test_new_lists_an_item_once_and_a_changed_one_again(self):
        mine = self.task("Add the cancel button")
        prs = [pr(262, votes=[(LEAD, -5)])]
        azure = FakeAzure(self.bpath, prs=prs, pr_items={262: [mine]})
        first = self.collect(azure, new=True, pcs_root=self.pcs)["items"]
        self.assertEqual([e["kind"] for e in first], ["start", "review"])
        self.assertTrue(os.path.isfile(os.path.join(self.pcs, "dev1", ".factory", "inbox-seen.json")))
        self.assertEqual(self.collect(azure, new=True, pcs_root=self.pcs)["items"], [])
        prs[0]["reviewers"][0]["vote"] = 10
        again = self.collect(azure, new=True, pcs_root=self.pcs)["items"]
        self.assertEqual([(e["kind"], e["id"]) for e in again], [("review", 262)])
        self.assertEqual(self.collect(azure, new=True, pcs_root=self.pcs)["items"], [])
        self.assertEqual(len(self.collect(azure)["items"]), 2)          # without --new everything is listed

    def test_a_waiting_task_that_becomes_startable_is_new_once(self):
        first = self.task("The contract", key="T1", who=OTHER, state="Active")
        second = self.task("The screen", key="T2", depends="T1")
        azure = FakeAzure(self.bpath)
        self.assertEqual([e["kind"] for e in self.collect(azure, new=True, pcs_root=self.pcs)["items"]], ["waits"])
        item = self.boards.get(first)
        self.boards.update(first, {cycle.FIELD_LANDED: RECEIPT}, item["rev"])
        self.assertEqual([(e["kind"], e["id"]) for e in self.collect(azure, new=True, pcs_root=self.pcs)["items"]],
                         [("start", second)])
        self.assertEqual(self.collect(azure, new=True, pcs_root=self.pcs)["items"], [])

    def test_new_without_a_pc_keeps_the_seen_list_under_this_computers_name(self):
        self.task("Add the cancel button")
        with mock.patch.dict(os.environ, {"FACTORY_PC": "LAPTOP-2"}):
            self.collect(FakeAzure(self.bpath), new=True, pc=None, pcs_root=self.pcs)
        self.assertTrue(os.path.exists(inbox.seen_path(self.pcs, "LAPTOP-2")))


class ShapeTests(Base):
    def test_json_is_a_stable_list_of_five_keys(self):
        self.task("Add the cancel button")
        out = self.collect(FakeAzure(self.bpath))
        listed = json.loads(inbox.to_json(out))
        self.assertIsInstance(listed, list)
        self.assertEqual([sorted(e) for e in listed], [["id", "kind", "next", "title", "why"]])
        self.assertIsInstance(listed[0]["id"], int)
        self.assertEqual(inbox.to_json(out), inbox.to_json(self.collect(FakeAzure(self.bpath))))

    def test_text_ends_every_line_with_its_next_command(self):
        mine = self.task("Add the cancel button")
        text = inbox.render(self.collect(FakeAzure(self.bpath)))
        lines = [l for l in text.splitlines() if str(mine) in l]
        self.assertEqual(len(lines), 1)
        self.assertTrue(lines[0].endswith("factory start %d --repo C:/src/shop" % mine))
        self.assertIn("nothing waits", inbox.render({"role": "developer", "who": "Dev One", "items": []}))


def cli(*args, env_extra=None):
    env = dict(os.environ, PYTHONPATH=_util.LIB, **(env_extra or {}))
    r = subprocess.run([sys.executable, "-m", "factory"] + list(args), capture_output=True, text=True, env=env)
    return r.returncode, r.stdout, r.stderr


class InboxCliTests(Base):
    def test_help_names_its_options(self):
        code, out, _ = cli("inbox", "--help")
        self.assertEqual(code, 0)
        for flag in ("--pc", "--json", "--new", "--repo", "--role", "--days"):
            self.assertIn(flag, out)

    def test_no_token_file_is_refused(self):
        code, _, err = cli("--boards", "fake:" + self.bpath, "inbox", "--pc", "dev1",
                           env_extra={"FACTORY_ENV": os.path.join(self.dir, "missing.env")})
        self.assertEqual(code, 3)
        self.assertIn("refused", err)

    def run_main(self, *args):
        from factory import __main__ as M
        buf = io.StringIO()
        with mock.patch.object(inbox, "azure_call", lambda: FakeAzure(self.bpath)), \
                mock.patch.object(M.launcher, "PROJECT_ROOT", self.root), contextlib.redirect_stdout(buf):
            code = M.main(["--boards", "fake:" + self.bpath, "--pcs", self.pcs, "inbox"] + list(args))
        return code, buf.getvalue()

    def test_json_new_then_nothing_new(self):
        mine = self.task("Add the cancel button")
        code, out = self.run_main("--pc", "dev1", "--json", "--new", "--repo", "C:/src/shop")
        self.assertEqual(code, 0)
        self.assertEqual([(e["kind"], e["id"]) for e in json.loads(out)], [("start", mine)])
        code, out = self.run_main("--pc", "dev1", "--json", "--new")
        self.assertEqual((code, json.loads(out)), (0, []))

    def test_new_without_a_pc_uses_this_pc(self):
        self.task("Add the cancel button")
        with mock.patch.dict(os.environ, {"FACTORY_PC": "LAPTOP-2"}):
            code, _ = self.run_main("--json", "--new")
        self.assertEqual(code, 0)
        self.assertTrue(os.path.exists(inbox.seen_path(self.pcs, "LAPTOP-2")))


if __name__ == "__main__":
    unittest.main()
