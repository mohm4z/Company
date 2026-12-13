"""The launcher: it binds a task only to a claim this PC holds and starts no process (item 31), keeps the
binding outside the worktree, revokes a binding whose claim moved, and freezes the publication record at the person's push."""
import hashlib
import json
import os
import subprocess
import sys
import tempfile
import unittest

import _util
from factory import boards as B
from factory import binding as BND
from factory import claims, launcher, verify


def git(cwd, *a):
    return subprocess.run(["git"] + list(a), cwd=cwd, check=True, capture_output=True, text=True).stdout.strip()


class LauncherTests(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-launch-")
        self.origin = os.path.join(self.dir, "origin.git")
        git(self.dir, "init", "-q", "--bare", "-b", "main", self.origin)
        self.repo = os.path.join(self.dir, "repo")
        git(self.dir, "clone", "-q", self.origin, self.repo)
        git(self.repo, "config", "user.email", "t@t"); git(self.repo, "config", "user.name", "t")
        with open(os.path.join(self.repo, ".gitignore"), "w") as f:
            f.write(".verify/\n")
        with open(os.path.join(_util.FIXTURES, "factory.json")) as src, open(os.path.join(self.repo, "factory.json"), "w") as dst:
            dst.write(src.read())
        git(self.repo, "add", "-A"); git(self.repo, "commit", "-qm", "base"); git(self.repo, "push", "-q", "origin", "HEAD:main")
        git(self.repo, "push", "-q", "origin", "HEAD:sprint/01"); git(self.repo, "fetch", "-q", "origin")
        self.pcs = os.path.join(self.dir, "pcs")
        self.bpath = os.path.join(self.dir, "boards.json")
        self.boards = B.FakeBoards(self.bpath)
        self.spec = "fake:" + self.bpath
        self.set_sprint("P\\Sprint 01")
        self.item = self.boards.create("Task", {"System.Title": "Cancel endpoint", "System.State": "Ready",
                                                B.FIELD_PATHS: "src/Orders.Api/Cancel/**\ntests/Orders.Api.Tests/Cancel/**"})["id"]

    def set_sprint(self, path):
        data = {}
        if os.path.exists(self.bpath):
            with open(self.bpath, encoding="utf-8") as f:
                data = json.load(f)
        data["current_iteration"] = path
        with open(self.bpath, "w", encoding="utf-8") as f:
            json.dump(data, f)

    def write_config(self, **changes):
        with open(os.path.join(self.repo, "factory.json"), encoding="utf-8") as f:
            config = json.load(f)
        config.update(changes)
        with open(os.path.join(self.repo, "factory.json"), "w", encoding="utf-8") as f:
            json.dump(config, f)

    def claim(self, pc="dev1"):
        return claims.claim(self.boards, self.item, pc, record_dir=os.path.join(launcher.pc_dir(self.pcs, pc), "claims"))

    def launch(self, pc="dev1", **kw):
        return launcher.launch(self.item, pc, "coder", self.pcs, self.repo, self.spec, **kw)

    def test_no_claim_record_refused(self):
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch()
        self.assertIn("no claim record", str(cm.exception))

    def test_claim_held_elsewhere_refused(self):
        self.claim("dev1")
        claims.reassign(self.boards, self.item, "dev2")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch("dev1")
        self.assertIn("dev2", str(cm.exception))

    def test_item_without_paths_refused(self):
        it = self.boards.get(self.item)
        self.boards.update(self.item, {B.FIELD_PATHS: ""}, it["rev"])
        self.claim()
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch()
        self.assertIn("lists no paths", str(cm.exception))

    def test_a_base_that_is_not_a_remote_branch_refused(self):
        self.claim()
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch(base="main")
        self.assertIn("origin/<branch>", str(cm.exception))

    def test_a_design_launch_works_on_the_items_docs_branch(self):
        # Step 5: the SA's docs session is bound to its item and works on docs/<item>-<slug>, where the contract may be written.
        self.claim()
        out = launcher.launch(self.item, "dev1", "solution-architect", self.pcs, self.repo, self.spec)
        self.assertTrue(out["branch"].startswith("docs/%d-cancel-endpoint" % self.item))
        self.assertEqual(BND.load(out["binding"])["branch"], out["branch"])

    def test_launch_binds_outside_the_worktree(self):
        self.claim()
        out = self.launch()
        self.assertTrue(out["branch"].startswith("task/%d-cancel-endpoint" % self.item))
        b = BND.load(out["binding"])
        self.assertIsNone(_rel(out["binding"], b["worktree"]))
        self.assertIsNone(_rel(b["state_dir"], b["worktree"]))
        self.assertEqual(b["paths"], ["src/Orders.Api/Cancel/**", "tests/Orders.Api.Tests/Cancel/**"])
        self.assertEqual(sorted(out), ["base", "binding", "branch", "worktree"])      # item 31: nothing to run, no process
        self.assertEqual(out["base"], b["base_sha"])

    def test_watch_revokes_the_binding_when_the_claim_moves(self):
        self.claim()
        out = self.launch()
        b = BND.load(out["binding"])
        self.assertIsNone(launcher.watch_once(out["binding"]))
        self.claim()                                                  # a repeat claim moves the generation
        self.assertIn("generation", launcher.watch_once(out["binding"]))
        self.assertTrue(BND.revoked(b))                               # the guard now refuses every write in its worktree

    def test_push_refuses_a_change_outside_the_items_paths(self):
        self.claim()
        out = self.launch()
        wt = out["worktree"]
        git(wt, "config", "user.email", "t@t"); git(wt, "config", "user.name", "t")
        os.makedirs(os.path.join(wt, "docs"))
        with open(os.path.join(wt, "docs", "Outside.md"), "w") as f:
            f.write("outside the item's paths")
        git(wt, "add", "docs/Outside.md"); git(wt, "commit", "-qm", "a file outside")
        b = BND.load(out["binding"])
        verify.run(wt, b["base_sha"], runner=lambda argv, cwd: (0, "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1"))
        with open(os.path.join(wt, ".verify", "report.md"), "w", encoding="utf-8") as f:
            f.write("RESULT: done\n")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.push(out["binding"])
        self.assertIn("leaves the item's paths", str(cm.exception))
        self.assertIn("docs/Outside.md", str(cm.exception))
        # the launch reserved the branch at its base; the refused push moved nothing
        remote = git(self.origin, "rev-parse", "refs/heads/" + out["branch"])
        self.assertEqual(remote, b["base_sha"])
        self.assertNotEqual(remote, git(wt, "rev-parse", "HEAD"))

    def test_the_worktree_starts_from_the_pinned_commit_not_the_moving_ref(self):
        self.claim()
        pinned = git(self.repo, "rev-parse", "origin/sprint/01")
        git(self.repo, "update-ref", "refs/remotes/origin/sprint/01", git(self.repo, "commit-tree", "-p", pinned, "-m", "moved",
                                                                     git(self.repo, "rev-parse", pinned + "^{tree}")))
        out = self.launch(base_commit=pinned)
        self.assertEqual(git(out["worktree"], "rev-parse", "HEAD"), pinned)
        self.assertEqual(BND.load(out["binding"])["base_sha"], pinned)

    def test_a_repeat_start_records_the_base_its_kept_worktree_contains(self):
        self.claim()
        first = self.launch()
        old = BND.load(first["binding"])["base_sha"]
        newer = git(self.repo, "commit-tree", "-p", old, "-m", "moved", git(self.repo, "rev-parse", old + "^{tree}"))
        git(self.repo, "update-ref", "refs/remotes/origin/sprint/01", newer)
        again = self.launch(base_commit=newer)
        self.assertEqual(again["worktree"], first["worktree"])
        self.assertEqual(BND.load(again["binding"])["base_sha"], old)

    def test_push_refuses_evidence_whose_base_would_narrow_the_scope(self):
        self.claim()
        out = self.launch()
        wt = out["worktree"]
        os.makedirs(os.path.join(wt, "docs"))
        with open(os.path.join(wt, "docs", "Outside.md"), "w") as f:
            f.write("outside the item's paths")
        git(wt, "config", "user.email", "t@t"); git(wt, "config", "user.name", "t")
        git(wt, "add", "docs/Outside.md"); git(wt, "commit", "-qm", "a file outside")
        forged = git(wt, "rev-parse", "HEAD")                    # a diff against HEAD itself would show nothing
        verify.run(wt, forged, runner=lambda argv, cwd: (0, "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1"))
        with open(os.path.join(wt, ".verify", "report.md"), "w", encoding="utf-8") as f:
            f.write("RESULT: done\n")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.push(out["binding"])
        self.assertIn("is not a commit of", str(cm.exception))
        verify.run(wt, "origin/sprint/01", runner=lambda argv, cwd: (0, "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1"))
        with self.assertRaises(launcher.LaunchRefused) as named:     # a ref name would be resolved again later
            launcher.push(out["binding"])
        self.assertIn("names no commit id", str(named.exception))

    def test_a_rename_counts_both_its_sides_as_changed(self):
        from factory import gitutil
        git(self.repo, "mv", "factory.json", "moved.json"); git(self.repo, "commit", "-qm", "rename")
        changed = gitutil.changed_files(self.repo, "HEAD~1")
        self.assertIn("factory.json", changed)
        self.assertIn("moved.json", changed)

    def test_push_freezes_the_record_and_refuses_stale_evidence(self):
        self.claim()
        out = self.launch()
        wt = out["worktree"]
        os.makedirs(os.path.join(wt, "src", "Orders.Api", "Cancel"))
        with open(os.path.join(wt, "src", "Orders.Api", "Cancel", "A.cs"), "w") as f:
            f.write("class A {}")
        git(wt, "config", "user.email", "t@t"); git(wt, "config", "user.name", "t")
        git(wt, "add", "-A"); git(wt, "commit", "-qm", "cancel endpoint")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.push(out["binding"])
        self.assertIn("no evidence", str(cm.exception))
        b = BND.load(out["binding"])
        verify.run(wt, b["base_sha"], runner=lambda argv, cwd: (0, "Passed!  - Failed: 0, Passed: 2, Skipped: 0, Total: 2"))
        with open(os.path.join(wt, "src", "Orders.Api", "Cancel", "A.cs"), "a") as f:
            f.write("// after verify")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.push(out["binding"])
        self.assertIn("verify again", str(cm.exception))
        git(wt, "checkout", "--", ".")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.push(out["binding"])
        self.assertIn("no report", str(cm.exception))
        with open(os.path.join(wt, ".verify", "report.md"), "w", encoding="utf-8") as f:
            f.write("RESULT: done\n")
        rec = launcher.push(out["binding"])
        self.assertEqual(rec["head"], git(wt, "rev-parse", "HEAD"))
        self.assertEqual(git(self.origin, "rev-parse", "refs/heads/" + rec["branch"]), rec["head"])
        self.assertEqual(rec["verify_digest"], verify.digest(wt))
        with open(os.path.join(wt, ".verify", "report.md"), "rb") as f:
            self.assertEqual(rec["report_digest"], hashlib.sha256(f.read()).hexdigest())
        self.assertEqual((rec["target"], b["repo_name"]), ("refs/heads/sprint/01", "origin"))
        self.claim("dev1")                                            # the claim moves: no push on the old binding
        with self.assertRaises(launcher.LaunchRefused):
            launcher.push(out["binding"])


    def test_a_pc_name_that_is_not_one_plain_folder_is_refused(self):
        for bad in ("con", "NUL.txt", "dev1.", "dev1 ", "a/b", "a\\b", "", "..", "c:"):
            with self.subTest(pc=bad):
                with self.assertRaises(launcher.LaunchRefused) as cm:
                    launcher.check_folder_name(bad, "PC name")
                self.assertIn("plain folder name", str(cm.exception))
        self.assertEqual(launcher.check_folder_name("dev-1.lab", "PC name"), "dev-1.lab")

    def test_a_one_word_title_still_makes_a_two_word_slug(self):
        self.assertEqual(launcher.slug("Cancel"), "cancel-task")
        self.assertEqual(launcher.slug("!!!"), "work-task")
        self.assertEqual(launcher.slug("Cancel an order now please today"), "cancel-an-order-now-please")

    def test_the_launch_records_the_work_item_and_reserves_the_branch_at_its_base(self):
        self.claim()
        out = self.launch()
        b = BND.load(out["binding"])
        self.assertEqual(git(self.repo, "config", "--get", "branch.%s.kitTask" % out["branch"]), str(self.item))
        self.assertEqual(git(self.origin, "rev-parse", "refs/heads/" + out["branch"]), b["base_sha"])
        self.assertTrue(b["code_gate"])
        self.assertEqual(b["spec"], "specs/F/tasks/%d/SPEC.md" % self.item)

    def test_a_second_branch_for_the_same_item_is_refused(self):
        self.claim()
        git(self.repo, "branch", "task/%d-another-name" % self.item)
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch()
        self.assertIn("one branch per work item", str(cm.exception))

    def test_a_branch_name_taken_on_the_remote_is_never_reused(self):
        self.claim()
        base = git(self.repo, "rev-parse", "origin/sprint/01")
        other = git(self.repo, "commit-tree", "-p", base, "-m", "someone else's", git(self.repo, "rev-parse", "origin/sprint/01^{tree}"))
        git(self.repo, "push", "-q", "origin", "%s:refs/heads/task/%d-cancel-endpoint" % (other, self.item))
        git(self.repo, "fetch", "-q", "origin")
        git(self.repo, "branch", "-r", "-d", "origin/task/%d-cancel-endpoint" % self.item)
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch()
        self.assertIn("is taken", str(cm.exception))

    def test_a_task_starts_from_the_current_sprints_branch_and_targets_it(self):
        self.claim()
        out = self.launch()
        b = BND.load(out["binding"])
        self.assertEqual(b["target"], "refs/heads/sprint/01")
        self.assertEqual(b["base_sha"], git(self.repo, "rev-parse", "origin/sprint/01"))
        self.assertEqual(launcher.task_base(self.repo, "coder", self.boards), "origin/sprint/01")

    def test_the_integration_branch_follows_the_sprint(self):
        self.set_sprint("P\\Sprint 07")
        self.assertEqual(launcher.task_base(self.repo, "coder", self.boards), "origin/sprint/07")
        self.write_config(branches={"integration": "release-train"})
        self.assertEqual(launcher.task_base(self.repo, "coder", self.boards), "origin/release-train")

    def test_a_main_branch_is_never_a_tasks_base(self):
        self.claim()
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch(base="origin/main")
        self.assertIn("main branch", str(cm.exception))
        self.assertFalse(os.path.exists(os.path.join(launcher.pc_dir(self.pcs, "dev1"), "bindings")))

    def test_no_integration_branch_or_no_sprint_is_refused(self):
        self.write_config(branches={})
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.task_base(self.repo, "coder", self.boards)
        self.assertIn("branches.integration", str(cm.exception))
        self.write_config(branches={"integration": "sprint/{sprint}"})
        for path in (None, "P\\Hardening"):
            with self.subTest(path=path):
                self.set_sprint(path)
                with self.assertRaises(launcher.LaunchRefused) as cm:
                    launcher.task_base(self.repo, "coder", self.boards)
                self.assertIn("sprint", str(cm.exception))

    def test_the_branch_kind_comes_from_the_items_type(self):
        for kind, prefix in (("Task", "task"), ("Bug", "bug"), ("User Story", "story"), ("Enhancement", "enhancement")):
            with self.subTest(kind=kind):
                self.assertEqual(launcher.branch_name(self.repo, "coder", kind, 12, "Cancel endpoint"),
                                 "%s/12-cancel-endpoint" % prefix)
        self.assertEqual(launcher.branch_name(self.repo, "solution-architect", "Task", 12, "Cancel endpoint"), "docs/12-cancel-endpoint")
        self.write_config(branches={"integration": "sprint/{sprint}", "kinds": {"Task": "feature"}})
        self.assertEqual(launcher.branch_name(self.repo, "coder", "Task", 12, "Cancel endpoint"), "feature/12-cancel-endpoint")
        with self.assertRaises(launcher.LaunchRefused) as cm:
            launcher.branch_name(self.repo, "coder", "Issue", 12, "Cancel endpoint")
        self.assertIn("branches.kinds", str(cm.exception))

    def test_a_second_branch_of_any_kind_for_the_same_item_is_refused(self):
        self.claim()
        git(self.repo, "branch", "bug/%d-old-name" % self.item)
        with self.assertRaises(launcher.LaunchRefused) as cm:
            self.launch()
        self.assertIn("one branch per work item", str(cm.exception))


def _rel(path, root):
    from factory.paths import relative
    return relative(path, root)


if __name__ == "__main__":
    unittest.main()


class TaskBranchShape(unittest.TestCase):
    """The command guard lets a developer push only a task branch: its shape names the same kinds the launcher gives a branch
    (BRANCH_KINDS, and docs for a design session), so the two cannot drift apart."""

    def test_the_guards_task_branch_names_the_launchers_kinds(self):
        import re
        path = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))),
                            "tools", "guards", "command-rules.json")
        with open(path, encoding="utf-8") as f:
            shape = json.load(f)["team_push"]["task_branch"]
        kinds = re.match(r"\^\(([a-z|]+)\)/", shape).group(1).split("|")
        self.assertEqual(sorted(kinds), sorted(set(launcher.BRANCH_KINDS.values()) | {"docs"}))
        for kind in kinds:
            self.assertTrue(re.match(shape, "%s/3303-cancel-order" % kind))
