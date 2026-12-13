"""The register's commands over the fake boards, and setup over a stand-in Azure."""
import json
import os
import re
import unittest

import _util
from factory import boards as B
from factory import register


class Register(unittest.TestCase):
    def setUp(self):
        self.d = _util.tempdir(self, "factory-register-")
        self.boards = B.FakeBoards(os.path.join(self.d, "boards.json"))

    def file(self, name, body):
        path = os.path.join(self.d, name)
        with open(path, "w", encoding="utf-8") as f:
            f.write(body if isinstance(body, str) else json.dumps(body))
        return path

    def test_add_checks_every_row_first_and_a_second_run_creates_nothing(self):
        rows = [{"type": "Epic", "title": "Orders"}, {"type": "Bug", "title": "Total wrong", "tags": "finding",
                                                       "severity": "2 - High", "description": "line 1\nline <2>"}]
        out = register.add(self.boards, self.file("rows.json", rows))
        self.assertEqual([("created" in r) for r in out["rows"]], [True, True])
        bug = self.boards.get(out["rows"][1]["created"])
        self.assertEqual(bug["fields"][register.FIELD_DESCRIPTION], "line 1<br>line &lt;2&gt;")
        again = register.add(self.boards, self.file("rows.json", rows))
        self.assertTrue(all("kept" in r for r in again["rows"]))

    def test_a_review_finding_is_assigned_to_the_developer_and_names_its_pull_request(self):
        rows = [{"type": "Bug", "title": "the cancel button stays enabled", "description": "x", "assigned": "dev1@example.com",
                 "pr": 41, "parent": None}]
        made = register.add(self.boards, self.file("rows.json", rows))["rows"][0]["created"]
        f = self.boards.get(made)["fields"]
        self.assertEqual(f["System.AssignedTo"], "dev1@example.com")
        self.assertIn("pull request 41", f["System.Description"])
        with self.assertRaises(register.Refused):
            register.add(self.boards, self.file("bad.json", [{"type": "Task", "title": "t", "pr": "forty-one"}]))

    def test_a_bad_row_sends_nothing(self):
        rows = [{"type": "Task", "title": "fine"}, {"type": "Bug", "title": "a finding", "tags": "finding"},
                {"type": "Story", "title": "x", "colour": "red"}]
        with self.assertRaises(register.Refused) as cm:
            register.add(self.boards, self.file("rows.json", rows))
        self.assertIn("Severity", str(cm.exception))
        self.assertIn("unknown keys colour", str(cm.exception))
        self.assertEqual(self.boards.find("Task", "fine"), [])

    def test_a_secret_in_a_row_or_a_note_stops_before_anything_leaves(self):
        token = "ghp_" + "A1b2C3d4E5f6G7h8I9j0K1l2M3n4"
        with self.assertRaises(register.Refused):
            register.add(self.boards, self.file("rows.json", [{"type": "Task", "title": "t", "description": "use " + token}]))
        item = self.boards.create("Task", {"System.Title": "t"})["id"]
        with self.assertRaises(register.Refused):
            register.note(self.boards, item, self.file("note.md", "token " + token))

    def test_show_full_reads_plain_text_and_the_parent(self):
        epic = self.boards.create("Epic", {"System.Title": "E"})["id"]
        story = self.boards.create("User Story", {"System.Title": "S", register.FIELD_ACCEPTANCE: "<ul><li>one</li><li>two</li></ul>",
                                                  register.FIELD_DESCRIPTION: "<div>why</div>"}, parent_id=epic)["id"]
        out = register.show(self.boards, [story, 99999])
        self.assertEqual((out["items"][0]["kind"], out["items"][0]["title"]), ("User Story", "S"))
        self.assertEqual(out["items"][0]["parent"], epic)
        self.assertEqual(out["items"][0]["acceptance"], "- one\n- two")
        self.assertEqual(out["items"][0]["description"], "why")
        self.assertEqual(len(out["missing"]), 1)

    def test_activate_then_close_needs_a_note_and_a_closed_item_is_not_reopened(self):
        item = self.boards.create("Task", {"System.Title": "t"})["id"]
        register.activate(self.boards, item)
        self.assertEqual(self.boards.get(item)["fields"]["System.State"], "Active")
        with self.assertRaises(register.Refused):
            register.close(self.boards, item, self.file("empty.md", " "))
        register.close(self.boards, item, self.file("note.md", "verified on Development"))
        self.assertEqual(self.boards.get(item)["fields"]["System.State"], "Closed")
        with self.assertRaises(register.Refused):
            register.activate(self.boards, item)


class Setup(unittest.TestCase):
    PROJECT_ID = "6f1c2a90-0000-4000-8000-000000000001"
    BACKLOG = "System.RequirementBacklogBehavior"

    def azure(self, customization="inherited", have=(), type_custom="inherited", project_status=200, types=("Task",), refuse=None):
        """A stand-in Azure that keeps what setup creates, so a second run on the same call sees it. refuse: (path, status, message)
        answers that POST with that status."""
        calls = []
        state = {"fields": set(have), "on": {}, "behaviors": {},
                 "types": {n: {"name": n, "referenceName": "Team." + n.replace(" ", ""), "customization": type_custom} for n in types},
                 "first": {"Team." + n.replace(" ", "") for n in types}}

        def call(method, path, body=None, org_level=False, version=None):
            calls.append((method, path, body))
            if refuse and method == "POST" and path == refuse[0]:
                return refuse[1], {"message": refuse[2]}
            # Azure as probed on 2026-12-12: the project by name gives its id; the properties take the id alone, a name answers 400
            if path == "projects/p":
                return (200, {"id": self.PROJECT_ID, "name": "p"}) if project_status == 200 else (project_status, {"message": "TF400813: refused"})
            if path == "projects/%s/properties" % self.PROJECT_ID:
                return 200, {"value": [{"name": "System.ProcessTemplateType", "value": "pid"}]}
            if path.startswith("projects/"):
                return 400, {"message": "The project id is not valid."}
            if path == "work/processes/pid":
                return 200, {"name": "Team", "customizationType": customization}
            if path == "wit/fields":
                if method == "GET":
                    return 200, {"value": [{"referenceName": r} for r in state["fields"]]}
                state["fields"].add(body["referenceName"])
                return 200, body
            if path == "work/processes/pid/workitemtypes":
                if method == "GET":
                    return 200, {"value": list(state["types"].values())}
                ref = "Team." + body["name"].replace(" ", "")
                state["types"][body["name"]] = {"name": body["name"], "referenceName": ref,
                                                "customization": "inherited" if body.get("inheritsFrom") else "custom"}
                return 201, {"referenceName": ref}
            on = re.fullmatch(r"work/processes/pid/workItemTypes/([^/]+)/fields", path)
            if on:
                if method == "GET":
                    had = set(have) if on.group(1) in state["first"] else set()   # a type made by setup starts with no field
                    return 200, {"value": [{"referenceName": r} for r in had | state["on"].get(on.group(1), set())]}
                state["on"].setdefault(on.group(1), set()).add(body["referenceName"])
                return 200, body
            level = re.fullmatch(r"work/processes/pid/workitemtypesbehaviors/([^/]+)/behaviors", path)
            if level:
                if method == "GET":
                    return 200, {"count": 0, "value": [{"behavior": {"id": b}, "isDefault": False} for b in state["behaviors"].get(level.group(1), [])]}
                state["behaviors"].setdefault(level.group(1), []).append(body["behavior"]["id"])
                return 200, body
            return 404, {"message": "no such resource in the stand-in: %s %s" % (method, path)}
        return call, calls

    @staticmethod
    def posts(calls):
        return [(p, b) for m, p, b in calls if m == "POST"]

    def test_a_dry_run_writes_nothing_and_says_what_it_would_do(self):
        call, calls = self.azure()
        out = register.setup(call=call)
        self.assertFalse(self.posts(calls))
        self.assertIn("field Custom.FactoryLanded: would be created", out["steps"])

    def test_apply_creates_the_missing_and_a_second_run_keeps_everything(self):
        call, calls = self.azure(type_custom="system")
        register.setup(call=call, apply=True)
        paths = [p for p, _ in self.posts(calls)]
        self.assertIn("work/processes/pid/workitemtypes", paths)
        self.assertEqual(paths.count("wit/fields"), len(register.KIT_FIELDS))
        del calls[:]
        register.setup(call=call, apply=True)
        self.assertFalse(self.posts(calls))

    def test_a_system_process_is_refused_with_the_manual_step(self):
        call, _ = self.azure(customization="system")
        with self.assertRaises(register.Refused) as cm:
            register.setup(call=call, apply=True)
        self.assertIn("inherited child", str(cm.exception))

    def test_the_properties_are_read_by_the_project_id_after_the_project(self):
        call, calls = self.azure()
        register.setup(call=call)
        paths = [p for _, p, _ in calls]
        self.assertEqual(paths[:2], ["projects/p", "projects/%s/properties" % self.PROJECT_ID])

    def test_a_400_shows_azures_own_message_and_names_no_scope(self):
        call, _ = self.azure(project_status=400)
        with self.assertRaises(register.Refused) as cm:
            register.setup(call=call)
        self.assertIn("HTTP 400 — Azure: TF400813: refused", str(cm.exception))
        self.assertNotIn("the token needs", str(cm.exception))

    def test_a_refused_token_names_the_scope_it_needs(self):
        call, _ = self.azure(project_status=403)
        with self.assertRaises(register.Refused) as cm:
            register.setup(call=call)
        self.assertIn("HTTP 403", str(cm.exception))
        self.assertIn("«Project and Team: Read»", str(cm.exception))

    # The lead, 2026-12-12: a kit type the process lacks is created by setup, on the backlog level its data names
    def test_a_dry_run_says_a_missing_kit_type_would_be_created_and_sends_nothing(self):
        call, calls = self.azure(types=("Task", "Bug", "User Story"))
        out = register.setup(call=call)
        self.assertFalse(self.posts(calls))
        self.assertIn("type Enhancement: would be created", out["steps"])
        self.assertIn("type Enhancement, backlog %s: would be set" % self.BACKLOG, out["steps"])
        for ref, _, _ in register.KIT_FIELDS:
            self.assertIn("type Enhancement, field %s: would be added" % ref, out["steps"])
        self.assertNotIn("type Enhancement: not in the process, skipped", out["steps"])

    def test_apply_creates_the_type_puts_it_on_its_backlog_and_adds_the_kit_fields(self):
        call, calls = self.azure(types=("Task", "Bug", "User Story"), have=[r for r, _, _ in register.KIT_FIELDS])
        register.setup(call=call, apply=True)
        posts = self.posts(calls)
        made = [b for p, b in posts if p == "work/processes/pid/workitemtypes"]
        self.assertEqual(len(made), 1)
        self.assertEqual(made[0]["name"], "Enhancement")
        self.assertIs(made[0]["isDisabled"], False)
        self.assertNotIn("inheritsFrom", made[0])
        self.assertTrue(made[0]["color"] and made[0]["icon"])
        levels = [b for p, b in posts if p == "work/processes/pid/workitemtypesbehaviors/Team.Enhancement/behaviors"]
        self.assertEqual(levels, [{"behavior": {"id": self.BACKLOG}, "isDefault": False}])
        added = [b["referenceName"] for p, b in posts if p == "work/processes/pid/workItemTypes/Team.Enhancement/fields"]
        self.assertEqual(sorted(added), sorted(r for r, _, _ in register.KIT_FIELDS))
        self.assertEqual([p for p, _ in posts].count("work/processes/pid/workitemtypes"), 1)   # the types the process had are not made again

    def test_a_second_run_keeps_the_created_type_its_backlog_and_its_fields(self):
        call, calls = self.azure(types=("Task", "Bug", "User Story"))
        register.setup(call=call, apply=True)
        del calls[:]
        out = register.setup(call=call, apply=True)
        self.assertFalse(self.posts(calls))
        self.assertIn("type Enhancement, backlog %s: kept" % self.BACKLOG, out["steps"])

    def test_a_type_azure_refuses_to_create_stops_with_azures_message(self):
        call, _ = self.azure(types=("Task",), refuse=("work/processes/pid/workitemtypes", 400, "VS403000: the name is reserved"))
        with self.assertRaises(register.Refused) as cm:
            register.setup(call=call, apply=True)
        self.assertIn("Enhancement", str(cm.exception))
        self.assertIn("Azure: VS403000: the name is reserved", str(cm.exception))

    def test_a_refused_backlog_level_stops_with_azures_message(self):
        call, _ = self.azure(types=("Task",), refuse=("work/processes/pid/workitemtypesbehaviors/Team.Enhancement/behaviors", 400, "VS402000: bad behavior"))
        with self.assertRaises(register.Refused) as cm:
            register.setup(call=call, apply=True)
        self.assertIn("Azure: VS402000: bad behavior", str(cm.exception))

    def test_every_type_setup_may_create_names_its_look_and_a_backlog_level(self):
        for name, made in register.NEW_TYPES.items():
            self.assertIn(name, register.KIT_TYPES)
            self.assertTrue(made["color"] and made["icon"] and made["backlog"].endswith("BacklogBehavior"), name)


if __name__ == "__main__":
    unittest.main()
