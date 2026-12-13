"""The code gate: no coder write before the developer's own lane spec passes and the second-family reviewer argued it. The
lead reviews nothing before the code: he reviews the pull request (CLAUDE.md «No enhancement without the lead's approval»)."""
import json
import os
import shutil
import unittest

import _util
from factory import boards as B
from factory import codegate, journal, policy
from factory.lane_spec import check_file as lane_check

GOOD = os.path.join(_util.FIXTURES, "lane-spec", "good-v3.md")
EXCERPT = os.path.join(_util.FIXTURES, "lane-spec", "excerpt.txt")


class CodeGate(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-gate-")
        self.wt = os.path.join(self.dir, "wt")
        rel = os.path.relpath(EXCERPT, _util.PROJECT)          # the fixture's excerpts name this path from the worktree's root
        os.makedirs(os.path.join(self.wt, os.path.dirname(rel)))
        shutil.copy(EXCERPT, os.path.join(self.wt, rel))
        self.item = 41
        self.binding = {"item": self.item, "generation": 1, "worktree": self.wt, "state_dir": os.path.join(self.dir, "state"),
                        "feature": "F", "code_gate": True, "profile": "coder", "paths": ["src/**"], "pc": "dev1"}
        self.spec = os.path.join(self.wt, "specs", "F", "tasks", str(self.item), "SPEC.md")
        os.makedirs(os.path.dirname(self.spec))
        shutil.copy(GOOD, self.spec)
        self.journal = os.path.join(self.dir, "journal", "%d.jsonl" % self.item)

    def argued(self, status="answered"):
        journal.seat(self.journal, "argue", "codex", status, 0 if status == "not-asked" else 1)

    def open(self, binding=None):
        return codegate.open_gate(binding or self.binding, lane_check, self.journal)

    def write_event(self):
        return {"tool_name": "Write", "tool_input": {"file_path": os.path.join(self.wt, "src", "A.cs")}, "cwd": self.wt}

    def test_without_a_gate_the_coder_writes_no_source(self):
        d = policy.decide(self.write_event(), self.binding)
        self.assertEqual(d.decision, policy.DENY)
        self.assertIn("factory code-gate", d.reason)

    def test_a_binding_without_the_gate_flag_is_unchanged(self):
        self.assertIsNone(codegate.refusal(dict(self.binding, code_gate=False)))

    def test_the_spec_and_its_argue_open_the_gate_with_no_approval_asked(self):
        with self.assertRaises(codegate.Refused) as cm:
            self.open()
        self.assertIn("factory argue", str(cm.exception))
        self.argued()
        gate = self.open()
        self.assertEqual(gate["spec_digest"], codegate.digest(self.spec))
        self.assertEqual(gate["argue"], "answered")
        self.assertNotIn("approval", gate)
        self.assertIsNone(codegate.refusal(self.binding))
        self.assertEqual(policy.decide(self.write_event(), self.binding).decision, policy.ALLOW)
        with open(os.path.join(self.binding["state_dir"], "spec-check.log"), encoding="utf-8") as f:
            self.assertEqual(f.read(), "exit=0\n")

    def test_an_argue_that_never_reached_the_reviewer_does_not_count(self):
        for status in ("not-asked", "silent"):
            with self.subTest(status=status):
                self.argued(status)
                with self.assertRaises(codegate.Refused):
                    self.open()

    def test_a_reviewer_that_refused_for_its_balance_opens_the_gate_and_says_so(self):
        self.argued("refused")
        self.assertEqual(self.open()["argue"], "refused")         # the evidence report carries it as UNVERIFIED

    def test_a_small_task_needs_the_spec_only(self):
        self.assertEqual(self.open(dict(self.binding, small=True))["argue"], "skipped: small")

    def test_a_spec_changed_after_its_gate_closes_it_until_the_developer_runs_it_again(self):
        self.argued()
        self.open()
        with open(self.spec, "a", encoding="utf-8") as f:
            f.write("\n")
        self.assertIn("changed after its gate", codegate.refusal(self.binding))
        self.open()                                               # no one else's word: the developer's own check again
        self.assertIsNone(codegate.refusal(self.binding))

    def test_a_failing_spec_never_opens_the_gate_and_keeps_its_log(self):
        with open(self.spec, "w", encoding="utf-8") as f:
            f.write("<!-- spec-template: 3 -->\n## STORY\n")
        self.argued()
        with self.assertRaises(codegate.Refused) as cm:
            self.open()
        self.assertIn("fails", str(cm.exception))
        with open(os.path.join(self.binding["state_dir"], "spec-check.log"), encoding="utf-8") as f:
            log = f.read()
        self.assertTrue(log.startswith("FAIL ") and log.endswith("exit=1\n"))
        self.assertIsNotNone(codegate.refusal(self.binding))

    def test_a_gate_of_another_claim_does_not_count(self):
        self.argued()
        self.open()
        self.assertIn("another claim", codegate.refusal(dict(self.binding, generation=2)))

    def test_the_spec_is_read_from_the_worktree_never_the_main_tree(self):
        os.remove(os.path.join(self.wt, os.path.relpath(EXCERPT, _util.PROJECT)))
        self.argued()
        with self.assertRaises(codegate.Refused):
            self.open()

    def test_the_plan_approval_is_gone(self):
        self.assertFalse(hasattr(codegate, "approve"))
        self.assertFalse(hasattr(codegate, "FIELD_PLAN"))


class Sprint(unittest.TestCase):
    def test_only_an_item_of_the_current_sprint_is_started(self):
        from factory import cycle
        d = _util.tempdir(self, "factory-sprint-")
        path = os.path.join(d, "boards.json")
        boards = B.FakeBoards(path)
        inside = boards.create("Task", {"System.IterationPath": "P\\Sprint 2"})
        outside = boards.create("Task", {"System.IterationPath": "P\\Sprint 1"})
        self.assertIsNone(cycle.in_current_sprint(boards, inside))           # a fake with no calendar refuses nothing
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
        data["current_iteration"] = "P\\Sprint 2"
        with open(path, "w", encoding="utf-8") as f:
            json.dump(data, f)
        self.assertIsNone(cycle.in_current_sprint(boards, inside))
        self.assertIn("not the current sprint", cycle.in_current_sprint(boards, outside))


if __name__ == "__main__":
    unittest.main()
