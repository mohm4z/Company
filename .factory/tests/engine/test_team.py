"""The team: its roster read from Azure, the PC registry (one Task, one line per person and PC), factory team and doctor's
"team" check. Nothing reaches Azure: a stand-in answers the calls and FakeBoards keeps the registry."""
import io
import json
import os
import unittest
from contextlib import redirect_stdout
from unittest import mock

import _util
from factory import boards as B
from factory import doctor, project_init as PI, team as T

ME = "id-dev1"
PROJECT_ID = "pid"


class Azure:
    """Answers what the roster reads: the current iteration, its capacities, the team's members, who is calling."""

    def __init__(self, members=(("id-dev1", "Dev One"), ("id-dev2", "Dev Two")), capacities=200, member_api=200,
                 iteration=True, me=(ME, "Dev One"), shape="teamMembers"):
        self.members = list(members)
        self.capacities = capacities
        self.member_api = member_api
        self.iteration = iteration
        self.me = me
        self.shape = shape
        self.calls = []

    def __call__(self, method, path, body=None, org_level=False, version=None, content_type=None, host=None, team=None, **kw):
        assert method == "GET", "the roster only reads"
        self.calls.append((path, team))
        if path == "connectionData":
            return 200, {"authenticatedUser": {"id": self.me[0], "providerDisplayName": self.me[1]}}
        if path == "work/teamsettings/iterations?$timeframe=current":
            return 200, {"value": [{"id": "it-7", "name": "Sprint 07", "path": "p\\Sprint 07"}] if self.iteration else []}
        if path == "work/teamsettings/iterations/it-7/capacities":
            if self.capacities != 200:
                return self.capacities, {"message": "TF400813: not authorized"}
            rows = [{"teamMember": {"id": i, "displayName": n, "uniqueName": n.replace(" ", ".") + "@example.org"}}
                    for i, n in self.members]
            return 200, {self.shape: rows}
        if path == "projects/p":
            return 200, {"id": PROJECT_ID, "name": "p", "defaultTeam": {"id": "tid", "name": "p Team"}}
        if path.startswith("projects/") and path.endswith("/members"):
            if self.member_api != 200:
                return self.member_api, {"message": "TF400813: not authorized"}
            return 200, {"value": [{"identity": {"id": i, "displayName": n}} for i, n in self.members]}
        raise AssertionError("unexpected call %s" % path)


class Base(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self, "factory-team-")
        self.boards = B.FakeBoards(os.path.join(self.dir, "boards.json"))

    def description(self):
        ids = self.boards.find("Task", T.REGISTRY_TITLE)
        self.assertEqual(len(ids), 1, "one registry, never two")
        return self.boards.get(ids[0])["fields"]["System.Description"]

    def lines(self):
        return T.parse_lines(self.description())


class Roster(Base):
    def test_the_capacities_api_is_read_first_for_the_current_sprint(self):
        az = Azure()
        roster = T.read_roster(az, "p")
        self.assertEqual(roster["source"], "capacities")
        self.assertEqual([m["name"] for m in roster["members"]], ["Dev One", "Dev Two"])
        self.assertEqual(roster["members"][0]["id"], "id-dev1")
        self.assertFalse(any(p.endswith("/members") for p, _ in az.calls), "the members API is not needed")

    def test_the_older_capacities_shape_is_read_too(self):
        roster = T.read_roster(Azure(shape="value"), "p")
        self.assertEqual(len(roster["members"]), 2)

    def test_the_named_team_is_asked_for(self):
        az = Azure()
        T.read_roster(az, "p", team="Shop Team")
        self.assertTrue(all(t == "Shop Team" for p, t in az.calls if p.startswith("work/")))

    def test_the_members_api_when_capacities_are_refused(self):
        az = Azure(capacities=401)
        roster = T.read_roster(az, "p")
        self.assertEqual(roster["source"], "members")
        self.assertEqual([m["name"] for m in roster["members"]], ["Dev One", "Dev Two"])
        self.assertIn(("projects/%s/teams/tid/members" % PROJECT_ID, None), az.calls, "the default team, by its id")

    def test_the_members_api_when_there_is_no_current_sprint(self):
        roster = T.read_roster(Azure(iteration=False), "p", team="Shop Team")
        self.assertEqual(roster["source"], "members")

    def test_both_refused_is_unread_with_both_statuses(self):
        with self.assertRaises(T.Unread) as e:
            T.read_roster(Azure(capacities=401, member_api=403), "p")
        self.assertIn("401", str(e.exception))
        self.assertIn("403", str(e.exception))
        self.assertIn("Work Items", str(e.exception))

    def test_the_caller_is_connection_datas_user(self):
        self.assertEqual(T.whoami(Azure()), {"id": ME, "name": "Dev One", "mail": ""})

    def test_the_name_shown_is_the_display_name_never_the_sign_in_mail(self):
        # item 28a: on the lead's PC connectionData's providerDisplayName was the sign-in e-mail; the e-mail is only a key
        mail = "dev.one@example.test"

        class Identities(Azure):
            def __init__(self, identities=200, **kw):
                super().__init__(me=(ME, mail), **kw)
                self.identities = identities

            def __call__(self, method, path, body=None, org_level=False, version=None, content_type=None, host=None,
                         team=None, **kw):
                if path.startswith("identities?identityIds="):
                    self.calls.append((path, host))
                    if self.identities != 200:
                        return self.identities, {"message": "TF400813: not authorized"}
                    return 200, {"value": [{"id": ME, "providerDisplayName": mail, "customDisplayName": "Dev One (custom)"}]}
                return super().__call__(method, path, body, org_level, version, content_type, host, team, **kw)

        got = T.whoami(Identities())
        self.assertEqual((got["name"], got["mail"]), ("Dev One (custom)", mail))
        self.assertEqual(T.whoami(Identities(identities=401), "p")["name"], "Dev One")   # the roster names the same id
        got = T.whoami(Identities(identities=401, members=()), "p")                   # nothing else knows: the e-mail stays
        self.assertEqual((got["name"], got["mail"]), (mail, mail))
        self.assertEqual(T.whoami(Azure())["name"], "Dev One")                         # a real name is asked nowhere else
        self.assertFalse([c for c in Azure().calls if c[0].startswith("identities")])

    def test_on_the_roster_by_id_then_by_name(self):
        roster = T.read_roster(Azure(), "p")
        self.assertTrue(T.on_roster({"id": "id-dev2", "name": "x"}, roster))
        self.assertTrue(T.on_roster({"id": "other", "name": "dev two"}, roster))
        self.assertFalse(T.on_roster({"id": "other", "name": "Someone"}, roster))

    def test_init_reads_the_roster_through_the_same_reader(self):
        az = Azure(capacities=401)
        mark, text = PI.step_team(az, {"id": PROJECT_ID, "defaultTeam": {"id": "tid", "name": "p Team"}}, "p", False, True,
                                  os.path.join(self.dir, "init.json"))
        self.assertEqual(mark, PI.OK_MARK, text)
        self.assertIn("Dev Two", text)
        self.assertTrue(any(p.endswith("/capacities") for p, _ in az.calls), "init asks the capacities first too")

    def test_init_names_the_scopes_when_neither_api_answers(self):
        mark, text = PI.step_team(Azure(capacities=401, member_api=403),
                                  {"id": PROJECT_ID, "defaultTeam": {"id": "tid", "name": "p Team"}}, "p", False, True,
                                  os.path.join(self.dir, "init.json"))
        self.assertEqual(mark, PI.LEFT_MARK)
        self.assertIn("Project settings → Teams", text)


class Registry(Base):
    def test_the_registry_is_made_on_first_use_and_tagged(self):
        self.assertIsNone(T.registry(self.boards, create=False))
        self.assertEqual(T.record(self.boards, "pc1", "Dev One", "2026-12-13", "abc1234"), "added")
        ids = self.boards.find("Task", T.REGISTRY_TITLE)
        self.assertEqual(len(ids), 1)
        self.assertIn(T.REGISTRY_TAG, self.boards.get(ids[0])["fields"]["System.Tags"])
        self.assertEqual(self.lines(), [{"pc": "pc1", "name": "Dev One", "date": "2026-12-13", "kit": "abc1234",
                                         "line": "Dev One — pc1 — ready — 2026-12-13, kit abc1234"}])

    def test_a_line_is_updated_in_place_never_added_twice(self):
        T.record(self.boards, "pc1", "Dev One", "2026-12-10", "aaa1111")
        T.record(self.boards, "pc2", "Dev One", "2026-12-10", "aaa1111")
        T.record(self.boards, "pc1", "Dev Two", "2026-12-11", "aaa1111")
        self.assertEqual(T.record(self.boards, "pc1", "Dev One", "2026-12-13", "bbb2222"), "updated")
        lines = self.lines()
        self.assertEqual([(l["pc"], l["name"]) for l in lines], [("pc1", "Dev One"), ("pc2", "Dev One"), ("pc1", "Dev Two")])
        self.assertEqual(lines[0]["kit"], "bbb2222")
        self.assertEqual(lines[0]["date"], "2026-12-13")

    def test_the_same_line_is_not_written_again(self):
        T.record(self.boards, "pc1", "Dev One", "2026-12-13", "abc1234")
        rev = self.boards.get(self.boards.find("Task", T.REGISTRY_TITLE)[0])["rev"]
        self.assertEqual(T.record(self.boards, "PC1", "Dev One", "2026-12-13", "abc1234"), "kept")
        self.assertEqual(self.boards.get(self.boards.find("Task", T.REGISTRY_TITLE)[0])["rev"], rev)

    def test_a_name_with_markup_is_kept_as_text(self):
        T.record(self.boards, "pc1", "Dev <One> & Co", "2026-12-13", "abc1234")
        self.assertNotIn("<One>", self.description())
        self.assertEqual(self.lines()[0]["name"], "Dev <One> & Co")

    def test_a_conflict_is_read_again_and_retried_once(self):
        T.record(self.boards, "pc9", "Dev Two", "2026-12-01", "aaa1111")
        racer = Racing(self.boards, lambda: T.record(self.boards, "pc2", "Dev Two", "2026-12-12", "aaa1111"))
        self.assertEqual(T.record(racer, "pc1", "Dev One", "2026-12-13", "abc1234"), "added")
        self.assertEqual(racer.updates, 2)
        self.assertEqual(sorted(l["pc"] for l in self.lines()), ["pc1", "pc2", "pc9"], "the other writer's line is kept")

    def test_a_second_conflict_is_raised(self):
        T.record(self.boards, "pc9", "Dev Two", "2026-12-01", "aaa1111")
        racer = Racing(self.boards, lambda: T.record(self.boards, "pc2", "Dev Two", "2026-12-12", "x%d" % racer.updates),
                       times=5)
        with self.assertRaises(B.Conflict):
            T.record(racer, "pc1", "Dev One", "2026-12-13", "abc1234")
        self.assertEqual(racer.updates, 2)


class Racing:
    """FakeBoards where another writer gets in just before each of the first `times` updates."""

    def __init__(self, inner, other, times=1):
        self.inner, self.other, self.times, self.updates = inner, other, times, 0

    def __getattr__(self, name):
        return getattr(self.inner, name)

    def update(self, item_id, fields, expected_rev, relations=()):
        self.updates += 1
        if self.updates <= self.times:
            self.other()
        return self.inner.update(item_id, fields, expected_rev, relations)


class Table(Base):
    def test_each_member_with_their_pcs_then_those_with_none(self):
        T.record(self.boards, "pc1", "Dev One", "2026-12-10", "aaa1111")
        T.record(self.boards, "pc2", "Dev One", "2026-12-12", "aaa1111")
        T.record(self.boards, "old", "Gone Person", "2026-11-01", "aaa1111")
        roster = T.read_roster(Azure(members=(("id-dev1", "Dev One"), ("id-dev2", "Dev Two"))), "p")
        t = T.team_table(roster, self.lines())
        self.assertEqual(t["members"][0]["name"], "Dev One")
        self.assertEqual([p["pc"] for p in t["members"][0]["pcs"]], ["pc1", "pc2"])
        self.assertEqual(t["members"][0]["last_ready"], "2026-12-12")
        self.assertEqual(t["no_pc"], ["Dev Two"])
        self.assertEqual([l["name"] for l in t["not_on_roster"]], ["Gone Person"])

    def test_factory_team_reads_only_and_prints_text_or_json(self):
        T.record(self.boards, "pc1", "Dev One", "2026-12-10", "aaa1111")
        rev = self.boards.get(self.boards.find("Task", T.REGISTRY_TITLE)[0])["rev"]
        out = io.StringIO()
        with redirect_stdout(out):
            code = T.main(as_json=False, call=Azure(), boards=self.boards, project="p", root=self.dir)
        self.assertEqual(code, 0)
        text = out.getvalue()
        self.assertIn("Dev One", text)
        self.assertIn("pc1", text)
        self.assertIn("2026-12-10", text)
        self.assertLess(text.index("Dev One"), text.index("Dev Two"), "the members with a PC first")
        out = io.StringIO()
        with redirect_stdout(out):
            T.main(as_json=True, call=Azure(), boards=self.boards, project="p", root=self.dir)
        data = json.loads(out.getvalue())
        self.assertEqual(data["no_pc"], ["Dev Two"])
        self.assertEqual(self.boards.get(self.boards.find("Task", T.REGISTRY_TITLE)[0])["rev"], rev, "read only")

    def test_factory_team_with_no_registry_yet_creates_nothing(self):
        out = io.StringIO()
        with redirect_stdout(out):
            T.main(as_json=True, call=Azure(), boards=self.boards, project="p", root=self.dir)
        self.assertEqual(json.loads(out.getvalue())["no_pc"], ["Dev One", "Dev Two"])
        self.assertEqual(self.boards.find("Task", T.REGISTRY_TITLE), [])

    def test_the_team_named_in_factory_json_is_read(self):
        with open(os.path.join(self.dir, "factory.json"), "w", encoding="utf-8") as f:
            json.dump({"team": "Shop Team"}, f)
        self.assertEqual(T.configured_team(self.dir), "Shop Team")
        self.assertIsNone(T.configured_team(os.path.join(self.dir, "nowhere")))
        az = Azure()
        with redirect_stdout(io.StringIO()):
            T.main(as_json=True, call=az, boards=self.boards, project="p", root=self.dir)
        self.assertTrue(all(t == "Shop Team" for p, t in az.calls if p.startswith("work/")))


class DoctorTeam(Base):
    def check(self, others_failed=False, az=None, pc="pc1", kit="abc1234"):
        return doctor.check_team(others_failed, call=az or Azure(), boards=self.boards, pc=pc, kit=kit, project="p",
                                 root=self.dir, today="2026-12-13")

    def test_a_missing_line_warns_and_is_written(self):
        status, found, fix = self.check()
        self.assertEqual(status, doctor.WARN)
        self.assertIn("written", found)
        self.assertEqual(self.lines()[0]["line"], "Dev One — pc1 — ready — 2026-12-13, kit abc1234")

    def test_a_current_line_on_the_roster_is_ok(self):
        self.check()
        status, found, fix = self.check()
        self.assertEqual(status, doctor.OK, found)

    def test_a_stale_line_warns_and_is_updated(self):
        self.check(kit="aaa1111")
        status, found, fix = self.check(kit="bbb2222")
        self.assertEqual(status, doctor.WARN)
        self.assertIn("aaa1111", found)
        self.assertEqual([l["kit"] for l in self.lines()], ["bbb2222"])

    def test_nothing_is_written_while_another_check_fails(self):
        status, found, fix = self.check(others_failed=True)
        self.assertEqual(status, doctor.WARN)
        self.assertIn("FAIL", found)
        self.assertEqual(self.boards.find("Task", T.REGISTRY_TITLE), [])

    def test_the_pc_is_this_computers_name_never_asked(self):
        with mock.patch.dict(os.environ, {"FACTORY_PC": "LAPTOP-2"}):
            status, found, fix = self.check(pc=None)
        self.assertEqual(status, doctor.WARN)
        self.assertIn("written", found)
        self.assertEqual(self.lines()[0]["line"], "Dev One — LAPTOP-2 — ready — 2026-12-13, kit abc1234")

    def test_this_pcs_old_line_is_rewritten_and_another_pcs_old_line_kept(self):
        # lines written before the ruling read «<folder pc> — <name>»
        item = T.registry(self.boards)
        old = "dev1 — Dev One — ready — 2026-12-01, kit aaa1111\nlead — Dev One — ready — 2026-12-02, kit aaa1111"
        self.boards.update(item["id"], {"System.Description": old}, item["rev"])
        self.assertEqual(T.record(self.boards, "DESKTOP-1", "Dev One", "2026-12-13", "abc1234", old_pcs=("dev1",)), "updated")
        self.assertEqual([l["line"] for l in self.lines()], ["Dev One — DESKTOP-1 — ready — 2026-12-13, kit abc1234",
                                                             "Dev One — lead — ready — 2026-12-02, kit aaa1111"])

    def test_an_old_line_is_read_by_the_member_it_names(self):
        item = T.registry(self.boards)
        self.boards.update(item["id"], {"System.Description": "pc7 — Dev Two — ready — 2026-12-01, kit aaa1111"}, item["rev"])
        T.record(self.boards, "DESKTOP-1", "Dev One", "2026-12-13", "abc1234")
        t = T.team_table(T.read_roster(Azure(), "p"), self.lines())
        self.assertEqual({m["name"]: [p["pc"] for p in m["pcs"]] for m in t["members"]},
                         {"Dev One": ["DESKTOP-1"], "Dev Two": ["pc7"]})
        self.assertEqual(t["not_on_roster"], [])

    def test_off_the_roster_warns_but_the_pc_is_still_recorded(self):
        self.check()
        status, found, fix = self.check(az=Azure(members=(("id-dev2", "Dev Two"),)))
        self.assertEqual(status, doctor.WARN)
        self.assertIn("roster", found)
        self.assertIn("Teams", fix)

    def test_never_fail_even_when_azure_refuses(self):
        status, found, fix = self.check(az=Azure(capacities=401, member_api=403))
        self.assertEqual(status, doctor.WARN)

        def boom(*a, **k):
            raise RuntimeError("no network")
        status, found, fix = self.check(az=boom)
        self.assertEqual(status, doctor.WARN)

    def test_run_all_writes_only_after_every_other_check(self):
        seen = {}

        def team(others_failed, **kw):
            seen["failed"] = others_failed
            return doctor.OK, "stub", None
        stubs = {n: (lambda *a, **k: (doctor.OK, "stub", None)) for n in (
            "check_python", "check_claude", "check_pcs", "check_env_file", "check_blocked_words", "check_git_config",
            "check_hooks", "check_manifest_tools", "check_user_settings", "check_shadowed_skills", "check_plugin_conflicts",
            "check_skill_descriptions", "check_azure", "check_scopes", "check_branch_policies", "check_tool",
            "check_reviewer")}
        stubs["check_pcs"] = lambda: (doctor.FAIL, "stub", "fix")
        with mock.patch.multiple(doctor, check_team=team, **stubs):
            rows = doctor.run_all()
        self.assertEqual(rows[-1]["check"], "team")
        self.assertIs(seen["failed"], True)
        with mock.patch.multiple(doctor, check_team=team, **stubs):
            names = [r["check"] for r in doctor.run_all(offline=True)]
        self.assertNotIn("team", names, "offline: no Azure")


if __name__ == "__main__":
    unittest.main()
