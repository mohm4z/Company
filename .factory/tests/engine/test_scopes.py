"""Item 30: the token's scopes are listed and checked at setup, never discovered afterwards (a developer's PC finished setup,
then factory inbox got HTTP 401: the token had Code but not Work Items, and doctor said only a vague «team» warning).

One list per role, in dev-pc.manifest.json «tokenScopes»; a live probe per scope right after the token is saved; every
refused call names the scope it needs. A stand-in answers for Azure: nothing here reaches it, and no real token file is read."""
import contextlib
import glob
import importlib
import io
import json
import os
import re
import sys
import unittest
from unittest import mock

import _util
from factory import boards as B
from factory import doctor, inbox, scopes
from factory import team as T

KIT = os.path.dirname(_util.ROOT)
MANIFEST = os.path.join(_util.ROOT, "tools", "dev-pc", "dev-pc.manifest.json")
# Azure's dialog: an area, then one of its levels
NAME = re.compile(r"(Code|Work Items|Project and Team|Identity|Process|Security): (Read, write, & manage|Read & write|Read & manage|Read)")
MADE_UP_TOKEN = "madeup0token0for0the0probe0test0never0real0000000000"


def listed(role):
    with open(MANIFEST, encoding="utf-8") as f:
        return [e["scope"] for e in json.load(f)["tokenScopes"][role]]


class Azure:
    """A stand-in Azure. connectionData names the caller; a refused area answers 401 to every call of its area; a write the
    probe sends (one Azure never carries out) answers 400 unless its area's write is refused (403). Records every call."""

    def __init__(self, refuse=(), write_refused=(), token_refused=False, repos=True):
        self.refuse, self.write_refused = set(refuse), set(write_refused)
        self.token_refused, self.repos = token_refused, repos
        self.calls = []

    def __call__(self, method, path, body=None, org_level=False, version=None, host=None, content_type=None, team=None,
                 timeout=None):
        self.calls.append((method, path, body, host))
        if path == "connectionData":
            if self.token_refused:
                return 401, {"message": "TF400813: the user is not authorized"}
            return 200, {"authenticatedUser": {"id": "me-id", "providerDisplayName": "Dev One"}}
        area = scopes.area_of(path, host)
        assert area, "a call with no scope: %s %s" % (method, path)
        if area in self.refuse:
            return 401, {"message": "TF400813: the user is not authorized to access this resource"}
        if method != "GET" and path != "wit/wiql":
            if area in self.write_refused:
                return 403, {"message": "TF401027: the token is not authorized to write"}
            return 400, {"message": "the request is incomplete"}
        if path == "git/repositories":
            return 200, {"value": [{"id": "rid", "name": "shop"}] if self.repos else []}
        if path == "wit/wiql":
            return 200, {"workItems": []}
        if path.startswith("projects/"):
            return 200, {"id": "pid", "name": "p", "value": [{"id": "tid"}], "defaultTeam": {"id": "tid"}}
        return 200, {"value": []}


def rows(result):
    return {r["scope"]: r for r in result["rows"]}


class TheOneList(unittest.TestCase):
    def test_each_role_lists_its_scopes_as_azures_dialog_names_them(self):
        for role in scopes.ROLES:
            with self.subTest(role=role):
                names = scopes.names(role)
                self.assertEqual(names, listed(role), "the list is the manifest's")
                for n in names:
                    self.assertRegex(n, "^%s$" % NAME.pattern)
                areas = [scopes.area(n) for n in names]
                self.assertEqual(len(areas), len(set(areas)), "one level per area")
                self.assertTrue(all(e["for"] for e in scopes.listed(role)), "each says what it is for")
        self.assertEqual(scopes.names("developer"),
                         ["Code: Read & write", "Work Items: Read & write", "Project and Team: Read", "Identity: Read"])
        lead = scopes.names("lead")
        for n in scopes.names("developer"):
            self.assertIn(scopes.area(n), [scopes.area(x) for x in lead], "the lead's token does what a developer's does")
        for n in ("Code: Read, write, & manage", "Process: Read, write, & manage", "Security: Read & manage"):
            self.assertIn(n, lead)

    def test_every_call_the_kit_makes_has_its_scope_in_the_list(self):
        # derived from the code: each Azure call's path names an area the lists hold; and no area is listed that nothing calls
        call = re.compile(r'''\(\s*"(GET|POST|PATCH|PUT|DELETE)",\s*(?:base \+ )?"([^"]+)"(.*)''')
        listed_areas = {scopes.area(n) for r in scopes.ROLES for n in scopes.names(r)}
        used = set()
        for path in glob.glob(os.path.join(_util.ROOT, "tools", "factory", "*.py")):
            with open(path, encoding="utf-8") as f:
                for i, line in enumerate(f, 1):
                    m = call.search(line)
                    if not m:
                        continue
                    host = "vssps" if 'host="vssps"' in m.group(3) else None
                    area = scopes.area_of(m.group(2), host)
                    where = "%s:%d %s %s" % (os.path.basename(path), i, m.group(1), m.group(2))
                    if m.group(2) == "connectionData":
                        self.assertIsNone(area, where)          # any token Azure accepts reads it: the token's own check
                        continue
                    with self.subTest(call=where):
                        self.assertIn(area, listed_areas)
                        used.add(area)
        self.assertEqual(used, listed_areas, "a listed scope no call needs")

    def test_a_scope_is_needed_at_the_roles_level(self):
        self.assertEqual(scopes.needed("Code"), "Code: Read & write")
        self.assertEqual(scopes.needed("Code", "lead"), "Code: Read, write, & manage")
        self.assertEqual(scopes.needed("Process"), "Process: Read, write, & manage")      # only the lead's list holds it
        self.assertEqual(scopes.area_of("identities?identityIds=x", "vssps"), "Identity")
        self.assertEqual(scopes.area_of("work/teamsettings/iterations?$timeframe=current"), "Work Items")
        self.assertIsNone(scopes.area_of("connectionData"))


class TheProbe(unittest.TestCase):
    def test_all_present_every_scope_is_ticked_and_setup_is_done(self):
        for role in scopes.ROLES:
            with self.subTest(role=role):
                result = scopes.probe(Azure(), "p", role)
                self.assertTrue(result["done"])
                self.assertEqual(result["token"]["mark"], scopes.OK)
                self.assertEqual([r["scope"] for r in result["rows"]], scopes.names(role), "one line per scope, in order")
                self.assertTrue(all(r["mark"] == scopes.OK for r in result["rows"]), result["rows"])
                self.assertEqual(result["missing"], [])

    def test_each_missing_scope_is_named_with_its_fix_and_setup_is_not_done(self):
        for role in scopes.ROLES:
            for name in scopes.names(role):
                if name in scopes.optional(role):
                    continue                                    # an optional scope: its own test below (item 30a)
                with self.subTest(role=role, scope=name):
                    result = scopes.probe(Azure(refuse={scopes.area(name)}), "p", role)
                    self.assertFalse(result["done"])
                    self.assertEqual(result["missing"], [name])
                    row = rows(result)[name]
                    self.assertEqual(row["mark"], scopes.NO)
                    self.assertIn("Edit the token in Azure, tick «%s», Save; the token itself does not change" % name, row["text"])
                    self.assertIn("401", row["text"])
                    others = [r for r in result["rows"] if r["scope"] != name]
                    self.assertTrue(all(r["mark"] == scopes.OK for r in others), others)

    def test_an_optional_scope_missing_is_information_and_setup_is_still_done(self):
        # item 30a: a developer's display name comes from the team's roster without Identity: Read (28a), so for a developer it
        # is optional: shown as «-» with what it adds, never ✗, never «missing»; for the lead (branch permissions) it stays needed
        result = scopes.probe(Azure(refuse={"Identity"}), "p")
        row = rows(result)["Identity: Read"]
        self.assertEqual(row["mark"], scopes.SKIP)
        self.assertIn("optional", row["text"])
        self.assertIn("roster", row["text"])
        self.assertTrue(result["done"])
        self.assertEqual(result["missing"], [])
        self.assertNotIn("✗", " | ".join(scopes.render(result)))
        self.assertTrue(scopes.probe(Azure(), "p")["done"])
        lead = scopes.probe(Azure(refuse={"Identity"}), "p", "lead")
        self.assertEqual(rows(lead)["Identity: Read"]["mark"], scopes.NO)
        self.assertFalse(lead["done"])
        self.assertIn("(optional", " | ".join(scopes.list_lines("developer")))
        self.assertNotIn("(optional", " | ".join(scopes.list_lines("lead")))
        found = doctor.check_scopes(Azure(refuse={"Identity"}), "p")
        self.assertEqual(found[0], doctor.OK, found)
        self.assertIn("optional", found[1])

    def test_a_write_scope_is_told_apart_from_read_by_a_write_azure_never_carries_out(self):
        for area in ("Code", "Work Items"):
            with self.subTest(area=area):
                az = Azure(write_refused={area})
                result = scopes.probe(az, "p")
                name = scopes.needed(area)
                self.assertEqual(result["missing"], [name])
                self.assertIn("write", rows(result)[name]["text"])
                self.assertIn("403", rows(result)[name]["text"])
        az = Azure()
        ok = rows(scopes.probe(az, "p"))
        self.assertIn("validated, never saved", ok["Work Items: Read & write"]["text"])
        self.assertIn("no branches", ok["Code: Read & write"]["text"])
        writes = [(m, p, b) for m, p, b, _ in az.calls if m != "GET" and p != "wit/wiql"]
        self.assertEqual(len(writes), 2, writes)
        for m, p, b in writes:                                  # each write is one Azure cannot carry out
            self.assertEqual(m, "POST")
            self.assertTrue("validateOnly=true" in p or (p.endswith("/pullrequests") and b == {}), (p, b))

    def test_what_no_harmless_request_proves_says_unverified_in_its_line(self):
        lead = rows(scopes.probe(Azure(), "p", "lead"))
        for name in ("Code: Read, write, & manage", "Process: Read, write, & manage", "Security: Read & manage"):
            with self.subTest(scope=name):
                self.assertEqual(lead[name]["mark"], scopes.OK)
                self.assertIn("UNVERIFIED", lead[name]["text"])
        dev = rows(scopes.probe(Azure(repos=False), "p"))
        self.assertIn("UNVERIFIED", dev["Code: Read & write"]["text"], "no repository: the write is not proved")
        for name in ("Work Items: Read & write", "Project and Team: Read", "Identity: Read"):
            self.assertNotIn("UNVERIFIED", dev[name]["text"])

    def test_a_refused_token_is_named_as_the_token_not_as_a_scope(self):
        result = scopes.probe(Azure(token_refused=True), "p")
        self.assertFalse(result["done"])
        self.assertEqual(result["token"]["mark"], scopes.NO)
        self.assertIn("the token itself", result["token"]["text"])
        self.assertTrue(all(r["mark"] == scopes.SKIP for r in result["rows"]))

    def test_an_azure_that_does_not_answer_is_never_a_tick(self):
        def silent(method, path, **kw):
            if path == "connectionData":
                return 200, {"authenticatedUser": {"id": "me-id"}}
            raise OSError("timed out")
        result = scopes.probe(silent, "p")
        self.assertFalse(result["done"])
        self.assertTrue(all(r["mark"] == scopes.NO for r in result["rows"]))
        self.assertIn("again", result["rows"][0]["text"])


class TheCommand(unittest.TestCase):
    def run_main(self, az, *args, **kw):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = scopes.main(*args, call=az, project="p", **kw)
        return code, out.getvalue()

    def test_it_prints_one_line_per_scope_and_exits_by_the_result(self):
        code, text = self.run_main(Azure())
        self.assertEqual(code, 0)
        for name in scopes.names("developer"):
            self.assertRegex(text, r"(?m)^  ✓ %s — " % re.escape(name))
        code, text = self.run_main(Azure(refuse={"Work Items"}))
        self.assertEqual(code, 1)
        self.assertRegex(text, r"(?m)^  ✗ Work Items: Read & write — ")
        self.assertIn("factory scopes", text.splitlines()[-1], "the last line says how to check again")
        self.assertEqual(self.run_main(Azure(token_refused=True))[0], 3)

    def test_json_is_ascii_for_setup_ps1(self):
        code, text = self.run_main(Azure(refuse={"Project and Team"}), "developer", True)
        self.assertEqual(code, 1)
        text.encode("ascii")                                    # whatever the console's code page
        got = json.loads(text)
        self.assertFalse(got["done"])
        self.assertEqual([r["scope"] for r in got["rows"]], scopes.names("developer"))
        self.assertEqual(rows(got)["Project and Team: Read"]["mark"], scopes.NO)

    def test_the_token_never_appears_in_output_or_on_a_command_line(self):
        # the real client, on a made-up token file; the network is a stand-in that records what would be sent
        folder = _util.tempdir(self, "factory-scopes-")
        env = os.path.join(folder, "made-up.env")
        with open(env, "w", encoding="utf-8") as f:
            f.write("AZDO_ORG=o\nAZDO_PROJECT=p\nAZDO_PAT=%s\n" % MADE_UP_TOKEN)
        sent = []

        class Answer:
            status = 200

            def __init__(self, request):
                self.request = request

            def __enter__(self):
                return self

            def __exit__(self, *a):
                return False

            def read(self):
                if "connectionData" in self.request.full_url:
                    return b'{"authenticatedUser": {"id": "me-id"}}'
                return b'{"value": [{"id": "rid"}], "workItems": []}'

        def urlopen(request, timeout=None):
            sent.append(request)
            return Answer(request)

        def no_process(*a, **k):
            raise AssertionError("the probe starts no process: %r" % (a,))
        kept = sys.modules.pop("factory.azdo", None)
        try:
            with mock.patch.dict(os.environ, {"FACTORY_ENV": env}), mock.patch("urllib.request.urlopen", urlopen), \
                    mock.patch("subprocess.run", no_process), mock.patch("subprocess.Popen", no_process):
                azdo = importlib.import_module("factory.azdo")
                out, err = io.StringIO(), io.StringIO()
                with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                    code = scopes.main("lead", call=azdo.call, project=azdo.PROJECT)
        finally:
            sys.modules.pop("factory.azdo", None)
            if kept is not None:
                sys.modules["factory.azdo"] = kept
        self.assertEqual(code, 0, out.getvalue())
        self.assertTrue(sent)
        for text in (out.getvalue(), err.getvalue(), " ".join(sys.argv)):
            self.assertNotIn(MADE_UP_TOKEN, text)
        for r in sent:
            self.assertNotIn(MADE_UP_TOKEN, r.full_url)
            self.assertNotIn(MADE_UP_TOKEN, (r.data or b"").decode("utf-8"))


class RefusedCallsNameTheirScope(unittest.TestCase):
    """A 401/403 anywhere a person meets it says «the token lacks <scope>», never a bare HTTP code."""

    def test_team_names_the_scope_each_read_needs(self):
        def refused(method, path, **kw):
            return 401, {"message": "TF400813"}
        with self.assertRaises(T.Unread) as cm:
            T.read_roster(lambda m, p, **kw: (200, {"value": []}) if "iterations" in p and "capacities" not in p
                          else (401, {}), "p")
        text = str(cm.exception)
        self.assertIn("the token lacks «Project and Team: Read»", text)
        self.assertIn("tick «Project and Team: Read»", text)
        with self.assertRaises(T.Unread) as cm:
            T.read_roster(refused, "p")
        self.assertIn("«Work Items: Read & write»", str(cm.exception))
        with self.assertRaises(T.Unread) as cm:
            T.whoami(refused)
        self.assertIn("the token itself", str(cm.exception))

    def test_inbox_names_the_scope_each_read_needs(self):
        def answer(status, area):
            def call(method, path, **kw):
                if path == "connectionData":
                    return 200, {"authenticatedUser": {"id": "me-id", "providerDisplayName": "Dev One"}}
                return (status, {"message": "TF400813"}) if scopes.area_of(path, kw.get("host")) == area else (200, {"value": []})
            return call
        for status in (401, 403):
            with self.subTest(status=status):
                with self.assertRaises(inbox.Refused) as cm:
                    inbox._wiql(answer(status, "Work Items"), ("Task",))
                self.assertIn("the token lacks «Work Items: Read & write»", str(cm.exception))
                with self.assertRaises(inbox.Refused) as cm:
                    inbox._active_prs(answer(status, "Code"))
                self.assertIn("the token lacks «Code: Read & write»", str(cm.exception))
        with self.assertRaises(inbox.Refused) as cm:
            inbox.whoami(lambda m, p, **kw: (401, {}))
        self.assertIn("the token itself", str(cm.exception))

    def test_the_boards_inbox_and_team_read_name_the_scope(self):
        # the first read of inbox on that PC: the sprint, through the Boards client
        boards = B.AzureBoards.__new__(B.AzureBoards)
        boards.azdo = mock.Mock(call=lambda m, p, **kw: (401, {"message": "TF400813"}), PROJECT="p", ORG="o")
        for read in (boards.current_iteration, lambda: boards.find("Task", "x"), lambda: boards.get(1)):
            with self.assertRaises(B.Unreadable) as cm:
                read()
            self.assertIn("the token lacks «Work Items: Read & write»", str(cm.exception))
        for write in (lambda: boards.update(1, {"System.Title": "x"}, 1), lambda: boards.create("Task", {"System.Title": "x"})):
            with self.assertRaises(RuntimeError) as cm:
                write()
            self.assertIn("the token lacks «Work Items: Read & write»", str(cm.exception))


class Doctor(unittest.TestCase):
    def test_each_missing_scope_is_a_fail_with_its_name(self):
        status, found, fix = doctor.check_scopes(call=Azure(refuse={"Work Items", "Project and Team"}))
        self.assertEqual(status, doctor.FAIL)
        self.assertIn("✗ Work Items: Read & write", found)
        self.assertIn("✗ Project and Team: Read", found)
        self.assertNotIn("✗ Code", found)
        self.assertIn("tick «Work Items: Read & write», «Project and Team: Read», Save; the token itself does not change", fix)
        status, found, fix = doctor.check_scopes(call=Azure())
        self.assertEqual(status, doctor.OK)
        for name in scopes.names("developer"):
            self.assertIn(name, found)
        status, found, fix = doctor.check_scopes(call=Azure(token_refused=True))
        self.assertEqual(status, doctor.FAIL)
        self.assertIn("the token itself", found)

    def test_the_azure_and_team_checks_name_the_scope_never_a_vague_warning(self):
        status, found, fix = doctor.check_azure(call=lambda *a, **k: (401, {}))
        self.assertEqual(status, doctor.FAIL)
        self.assertIn("«Project and Team: Read»", fix)
        status, found, fix = doctor.check_team(False, call=Azure(refuse={"Work Items", "Project and Team"}),
                                              boards=B.FakeBoards(os.path.join(_util.tempdir(self), "b.json")),
                                              pc="PC1", kit="abc1234", project="p")
        self.assertIn("«Work Items: Read & write»", found + (fix or ""))
        self.assertIn("«Project and Team: Read»", found + (fix or ""))

    def test_setup_ps1_places_the_scope_check(self):
        with open(os.path.join(_util.ROOT, "tools", "dev-pc", "setup.ps1"), encoding="utf-8-sig") as f:
            self.assertRegex(f.read(), r"# doctor: token scopes(\s|$)")


class DocsAndSkills(unittest.TestCase):
    """Every place a person reads the scopes lists exactly the one list, in its order; no other scope name is written there."""

    PLACES = {".factory/docs/dev-cycle.md": ("developer", "lead"), ".factory/FACTORY.md": ("lead",),
              ".claude/skills/pc-setup/SKILL.md": ("developer",), ".claude/skills/project-setup/SKILL.md": ("lead",),
              ".claude/skills/register-commands/SKILL.md": ()}

    def text(self, rel):
        with open(os.path.join(KIT, *rel.split("/")), encoding="utf-8") as f:
            return f.read()

    def test_each_lists_exactly_the_roles_scopes(self):
        for rel, roles in self.PLACES.items():
            text = self.text(rel)
            for role in roles:
                with self.subTest(place=rel, role=role):
                    lines = [l for l in text.splitlines() if ("Token scopes, %s:" % role) in l]
                    self.assertEqual(len(lines), 1, "one «Token scopes, %s:» line" % role)
                    self.assertEqual([m.group(0) for m in NAME.finditer(lines[0])], scopes.names(role))

    def test_no_other_scope_name_is_written_anywhere_a_person_reads(self):
        known = {n for r in scopes.ROLES for n in scopes.names(r)}
        for rel in self.PLACES:
            for m in NAME.finditer(self.text(rel)):
                with self.subTest(place=rel, name=m.group(0)):
                    self.assertIn(m.group(0), known)
            with self.subTest(place=rel):
                self.assertNotRegex(self.text(rel), r"Process: Read & manage|two scopes")

    def test_the_code_names_no_scope_of_its_own(self):
        # the names come from the list: the code holds areas and levels' meaning, never a second copy of a name
        for path in glob.glob(os.path.join(_util.ROOT, "tools", "factory", "*.py")) + \
                glob.glob(os.path.join(_util.ROOT, "tools", "hooks", "*.py")) + \
                [os.path.join(_util.ROOT, "tools", "dev-pc", "setup.ps1")]:
            with open(path, encoding="utf-8-sig") as f:
                found = [m.group(0) for m in NAME.finditer(f.read())]
            with self.subTest(file=os.path.basename(path)):
                self.assertEqual(found, [])


if __name__ == "__main__":
    unittest.main()
