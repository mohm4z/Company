"""The lead's project setup (factory init), the new sprint (factory sprint-start) and the sync's completion, over a stand-in Azure."""
import datetime
import json
import os
import shutil
import subprocess
import tempfile
import unittest

import _util  # noqa: F401  (puts the factory's lib on the path)
from factory import doctor, gatekeeper, project_init as PI, scopes

REPO_ID, PROJECT_ID, LEAD = "rid", "pid", "lead-id"
MAIN_SHA = "a" * 40
TYPES = {PI.POLICY_TYPES[name]: name for name in PI.POLICY_TYPES}


class FakeAzure:
    """Keeps what is created, so a second run sees it. Answers the GETs the steps read and the writes they make."""

    def __init__(self, repo=True, refs=("main",), policies=(), iterations=(), team_iterations=(), members=("Dev One",),
                 acl=None, refuse=()):
        self.repo = repo
        self.refs = {"refs/heads/" + r: MAIN_SHA for r in refs}
        self.policies = [dict(p) for p in policies]
        self.iterations = [dict(i) for i in iterations]
        self.team = list(team_iterations)
        self.members = list(members)
        self.acl = acl
        self.refuse = set(refuse)
        self.writes = []

    def __call__(self, method, path, body=None, org_level=False, version=None, content_type=None, host=None, **kw):
        # the token step's probe (scopes.py): a query, and two writes Azure cannot carry out; none changes anything
        probe = method == "POST" and (path == "wit/wiql" or "validateOnly=true" in path or
                                      (path.endswith("/pullrequests") and body == {}))
        if method != "GET" and not probe:
            self.writes.append((method, path, body))
        for r in self.refuse:
            if path.startswith(r):
                return 403, {"message": "TF401027: refused"}
        if path == "wit/wiql":
            return 200, {"workItems": []}
        if "validateOnly=true" in path:
            return 200, {"id": -1}
        if probe:
            return 400, {"message": "the pull request names no branches"}
        if path.startswith("projects/p/teams"):
            return 200, {"value": [{"id": "tid"}]}
        if path.startswith("accesscontrollists/") and "token=repoV2&" in path:
            return 200, {"value": []}
        if path == "projects/p":
            return 200, {"id": PROJECT_ID, "name": "p", "defaultTeam": {"id": "tid", "name": "p Team"}}
        if path == "projects/%s/teams/tid/members" % PROJECT_ID:
            return 200, {"value": [{"identity": {"displayName": m}} for m in self.members]}
        if path.startswith("projects/%s/teams" % PROJECT_ID):
            return 200, {"value": [{"id": "tid"}]}
        if path == "connectionData":
            return 200, {"authenticatedUser": {"id": LEAD, "providerDisplayName": "The Lead"}}
        if path in ("wit/workitemtypes", "work/processes"):
            return 200, {"value": []}
        if path == "git/repositories":
            return 200, {"value": [{"id": REPO_ID, "name": "shop"}] if self.repo else []}
        if path == "git/repositories/shop":
            return (200, {"id": REPO_ID, "name": "shop"}) if self.repo else (404, {"message": "TF401019: not found"})
        if path.startswith("git/repositories/%s/refs" % REPO_ID):
            if method == "GET":
                want = "refs/" + path.split("filter=", 1)[1]
                return 200, {"value": [{"name": n, "objectId": s} for n, s in self.refs.items() if n.startswith(want)]}
            assert content_type == "application/json", "the refs API takes a JSON list, not a JSON patch"
            for u in body:
                self.refs[u["name"]] = u["newObjectId"]
            return 200, {"value": [{"name": u["name"], "success": True} for u in body]}
        if path == "policy/configurations":
            if method == "GET":
                return 200, {"value": self.policies}
            cfg = dict(body, id=len(self.policies) + 48, type={"id": body["type"]["id"], "displayName": TYPES[body["type"]["id"]]})
            self.policies.append(cfg)
            return 200, cfg
        if path.startswith("policy/configurations/"):
            cid = int(path.rsplit("/", 1)[1])
            cfg = next(c for c in self.policies if c["id"] == cid)
            cfg.update(body, type={"id": body["type"]["id"], "displayName": TYPES[body["type"]["id"]]})
            return 200, cfg
        if path.startswith("accesscontrollists/"):
            if self.acl is None:
                return 403, {"message": "TF400813: not authorized"}
            token = path.split("token=", 1)[1].split("&", 1)[0]
            return 200, {"value": [a for a in self.acl if a["token"] == token]}
        if path.startswith("identities"):
            return 200, {"value": [{"descriptor": "d1", "providerDisplayName": "Build Service"}]}
        if path.startswith("wit/classificationnodes/Iterations"):
            if method == "GET":
                return 200, {"name": "p", "children": [
                    {"name": i["name"], "identifier": i["id"], "path": "\\p\\Iteration\\" + i["name"],
                     "attributes": {"startDate": i["start"] + "T00:00:00Z", "finishDate": i["finish"] + "T00:00:00Z"}}
                    for i in self.iterations]}
            node = {"name": body["name"], "id": "it-%d" % (len(self.iterations) + 1),
                    "start": body["attributes"]["startDate"][:10], "finish": body["attributes"]["finishDate"][:10]}
            self.iterations.append(node)
            return 201, {"identifier": node["id"], "name": node["name"], "path": "\\p\\Iteration\\" + node["name"]}
        if path.startswith("work/teamsettings/iterations") and path.endswith("/capacities"):
            return 200, {"teamMembers": [{"teamMember": {"id": m, "displayName": m}} for m in self.members]}
        if path.startswith("work/teamsettings/iterations"):
            if method == "GET":
                if "timeframe=current" in path:
                    cur = [i for i in self.iterations if i["id"] in self.team and i.get("current")]
                    return 200, {"value": [{"id": i["id"], "name": i["name"], "path": "p\\" + i["name"]} for i in cur]}
                return 200, {"value": [{"id": t} for t in self.team]}
            self.team.append(body["id"])
            return 200, {"id": body["id"]}
        raise AssertionError("unexpected call %s %s" % (method, path))


class Clone:
    """A made-up product root with the kit's files, a filled CLAUDE.md, a guard file and factory.json, in git."""

    def __init__(self, test, config=None, values=None, rule_paths=("src/**",), words="# made-up words\nzebrafish\nquokka\n"):
        self.root = tempfile.mkdtemp(prefix="factory-init-")
        test.addCleanup(shutil.rmtree, self.root, True)
        cfg = {"branches": {"integration": "sprint/{sprint}"},
               "release": {"targets": ["main"]},
               "verify": {"build": ["dotnet", "build", "Shop.slnx"]},
               "reviewer": {"model": "gpt-made-up", "effort": "high"}}
        cfg.update(config or {})
        self.write("factory.json", json.dumps(cfg))
        rows = values if values is not None else {n: "the shop's own %s" % n.lower() for n in PI.project_value_rows()}
        self.write(".factory/PROJECT-VALUES.md", "# Project values\nThe rules cite each row by its name: «Project values: <row>».\n\n"
                   "| Value | What the project writes here |\n|---|---|\n" +
                   "".join("| %s | %s |\n" % (k, v) for k, v in rows.items()))
        self.claude_md(rows.get("Answer language"))
        self.write("AGENTS.md", "x\n")
        self.write(".claude/settings.json", "{}\n")
        self.write(".claude/rules/code.md", "---\npaths:\n" + "".join('  - "%s"\n' % p for p in rule_paths) + "---\n")
        self.write(".claude/rules/code-rules.md", "---\npaths:\n  - \"src/**\"\n  - \"frontend/**\"\n---\n")
        self.write(".factory/FACTORY.md", "x\n")
        self.write(".factory/tools/guards/command-rules.json", json.dumps({
            "top_level": {"allowed": [".claude", ".factory", ".git", "AGENTS.md", "CLAUDE.md", "docs", "factory.json", "src"]},
            "secret_files": {"names": ["appsettings.Production.json"]},
            "worker_writes": {"allowed_inside": ["../lanes"]}}))
        self.write("src/Shop/Program.cs", "x\n")
        if words is not None:                                       # the project's blocked words: fake ones, committed
            self.write(".factory/tools/guards/blocked-words.txt", words)
        for args in (["init", "-q"], ["add", "-A"], ["-c", "user.email=t@t", "-c", "user.name=t", "commit", "-qm", "x"],
                     ["remote", "add", "origin", "https://dev.azure.com/o/p/_git/shop"]):
            subprocess.run(["git", *args], cwd=self.root, check=True, capture_output=True)

    def claude_md(self, answer_language):
        # CLAUDE.md keeps one line pointing at the values file and the one row every reply needs
        inline = "| Value | What the project writes here |\n|---|---|\n| Answer language | %s |\n" % answer_language \
            if answer_language is not None else ""
        self.write("CLAUDE.md", "# Rules\n\n## Project values\nProject values: `.factory/PROJECT-VALUES.md`; a rule names the "
                   "row it needs; read that row then.\n\n" + inline + "\n## Words\n")

    def write(self, rel, text):
        path = os.path.join(self.root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)


def ok_setup(call, apply=False, project=None):
    assert project == "p", "init passes the pinned project, never a stand-in"
    return {"process": "Team", "applied": apply, "steps": ["field Custom.FactoryLanded: kept"]}


def no_doctor():
    return [{"check": "python", "status": doctor.OK, "found": "3.15", "fix": None}]


class Init(unittest.TestCase):
    def setUp(self):
        self.memory = os.path.join(tempfile.mkdtemp(prefix="factory-mem-"), "init.json")
        self.addCleanup(shutil.rmtree, os.path.dirname(self.memory), True)

    def run_init(self, az, clone=None, apply=False, **kw):
        clone = clone or Clone(self)
        lines = []
        code = PI.init(az, clone.root, apply=apply, setup=kw.get("setup", ok_setup), doctor_rows=kw.get("doctor_rows", no_doctor),
                       out=lines.append, project="p", team_ok=kw.get("team_ok", True), memory=self.memory)
        return code, lines

    def item(self, lines, name):
        found = [l for l in lines if "[%s]" % name in l]
        self.assertTrue(found, "no [%s] in:\n%s" % (name, "\n".join(lines)))
        return found[0]

    def test_the_blocked_words_are_the_leads_step_with_its_check(self):
        # item 29: the list is the project's; the lead fills it here once and commits it, and every PC gets it with a pull
        az = FakeAzure()
        code, lines = self.run_init(az)
        self.assertIn("✓ [blocked words] 2 listed", self.item(lines, "blocked words"))
        example = os.path.join(PI.doctor.launcher.PLUGIN_ROOT, "tools", "guards", "blocked-words.example.txt")
        with open(example, encoding="utf-8") as f:
            placeholders = f.read()
        for name, clone, says in (
                ("no list", Clone(self, words=None), "blocked-words.example.txt"),
                ("no word", Clone(self, words="# notes only\n!an exception\n"), "blocked-words.example.txt"),
                ("the example's placeholders", Clone(self, words=placeholders), "placeholder"),
                ("broken", Clone(self, words="zebrafish\n!   \n"), "stops every message")):
            with self.subTest(case=name):
                code, lines = self.run_init(az, clone=clone)
                line = self.item(lines, "blocked words")
                self.assertIn("✗", line)
                self.assertIn(says, line)
                self.assertNotIn("zebrafish", line)
        clone = Clone(self, words=None)
        clone.write(".factory/tools/guards/blocked-words.txt", "zebrafish\nquokka\naxolotl\n")   # filled, not committed
        line = self.item(self.run_init(az, clone=clone)[1], "blocked words")
        self.assertIn("✗", line)
        self.assertIn("3 listed", line)
        self.assertIn("commit", line)
        self.assertIn("next pull", line)
        for word in ("zebrafish", "quokka", "axolotl"):
            self.assertNotIn(word, line)

    def test_a_dry_run_writes_nothing_and_numbers_every_step(self):
        az = FakeAzure()
        code, lines = self.run_init(az)
        self.assertEqual(az.writes, [])
        self.assertEqual(code, 1)                                   # policies would be created: still to do
        self.assertIn("✗", self.item(lines, "branch policies"))
        self.assertIn("would create", self.item(lines, "branch policies"))
        numbered = [l for l in lines if l.lstrip()[:1].isdigit()]
        self.assertEqual([int(l.split(".")[0]) for l in numbered], list(range(1, len(numbered) + 1)))
        for name in PI.STEP_NAMES:
            self.item(lines, name)

    def test_apply_creates_what_doctor_asks_for_and_a_second_run_changes_nothing(self):
        az = FakeAzure(iterations=[{"name": "Sprint 01", "id": "it-1", "start": "2026-12-14", "finish": "2026-12-27", "current": True}],
                       team_iterations=["it-1"], refs=("main", "sprint/01"))
        code, lines = self.run_init(az, apply=True)
        self.assertEqual(code, 0, "\n".join(lines))
        created = [w for w in az.writes if w[1] == "policy/configurations"]
        self.assertEqual(len(created), 8)                           # four on main, four on the sprint prefix
        status, found, _ = doctor.branch_policy_verdict(az.policies, REPO_ID, ["main"])
        self.assertEqual(status, doctor.OK, found)
        reviewers = [c["settings"] for c in az.policies if c["type"]["displayName"] == "Required reviewers"]
        self.assertTrue(all(r["requiredReviewerIds"] == [LEAD] and r["creatorVoteCounts"] for r in reviewers))
        merge = {c["settings"]["scope"][0]["refName"]: c["settings"] for c in az.policies
                 if c["type"]["displayName"] == "Require a merge strategy"}
        self.assertTrue(merge["refs/heads/sprint/"]["allowSquash"] and merge["refs/heads/sprint/"]["allowNoFastForward"])
        self.assertFalse(merge["refs/heads/main"]["allowSquash"])
        self.assertTrue(merge["refs/heads/main"]["allowNoFastForward"])
        self.assertEqual(merge["refs/heads/sprint/"]["scope"][0]["matchKind"], "Prefix")
        before = len(az.writes)
        code, lines = self.run_init(az, apply=True)
        self.assertEqual(code, 0)
        self.assertEqual(len(az.writes), before, "a second run wrote again")
        self.assertIn("kept", self.item(lines, "branch policies"))

    def test_a_wrong_policy_is_put_right_not_doubled(self):
        scope = [{"repositoryId": REPO_ID, "refName": "refs/heads/sprint/", "matchKind": "Prefix"}]
        wrong = {"id": 7, "isEnabled": True, "isBlocking": True,
                 "type": {"id": PI.POLICY_TYPES["Require a merge strategy"], "displayName": "Require a merge strategy"},
                 "settings": {"allowSquash": True, "allowNoFastForward": False, "scope": scope}}
        az = FakeAzure(policies=[wrong])
        self.run_init(az, apply=True)
        merges = [c for c in az.policies if c["type"]["displayName"] == "Require a merge strategy"
                  and c["settings"]["scope"][0]["refName"] == "refs/heads/sprint/"]
        self.assertEqual(len(merges), 1)
        self.assertTrue(merges[0]["settings"]["allowNoFastForward"])
        self.assertIn(("PUT", "policy/configurations/7"), [(w[0], w[1]) for w in az.writes])

    def test_the_merge_types_are_the_kits_rule_never_a_choice(self):
        clone = Clone(self, config={"release": {"targets": ["main"], "merge": ["squash"]}})
        az = FakeAzure()
        code, lines = self.run_init(az, clone=clone, apply=True)
        made = {c["settings"]["scope"][0]["refName"]: c["settings"] for c in az.policies
                if c["type"]["displayName"] == "Require a merge strategy"}
        self.assertEqual(sorted(made), ["refs/heads/main", "refs/heads/sprint/"])
        main = made["refs/heads/main"]
        self.assertEqual([k for k in sorted(PI.MERGE_TYPES.values()) if main.get(k)], ["allowNoFastForward"])
        sprint = made["refs/heads/sprint/"]
        self.assertEqual([k for k in sorted(PI.MERGE_TYPES.values()) if sprint.get(k)], ["allowNoFastForward", "allowSquash"])
        line = self.item(lines, "factory.json")                     # an old release.merge is not read, and said so
        self.assertIn("release.merge", line)
        self.assertIn("!", line.split("[")[0])

    def test_factory_json_without_the_reviewers_model_and_effort_is_a_step_left(self):
        # item 32: the argue needs both, on every PC; the lead's setup names them once in factory.json
        clone = Clone(self, config={"reviewer": {"model": "gpt-made-up"}})
        code, lines = self.run_init(FakeAzure(), clone=clone)
        line = self.item(lines, "factory.json")
        self.assertIn("✗", line)
        self.assertIn("reviewer.effort", line)
        self.assertIn("Main model and reviewer models", line)
        self.assertEqual(code, 1)

    def test_a_missing_repository_or_main_branch_is_the_leads_step(self):
        code, lines = self.run_init(FakeAzure(repo=False), apply=True)
        self.assertIn("✗", self.item(lines, "repository"))
        self.assertIn("create", self.item(lines, "repository").lower())
        code, lines = self.run_init(FakeAzure(refs=()), apply=True)
        self.assertIn("main", self.item(lines, "repository"))
        self.assertIn("✗", self.item(lines, "repository"))

    def test_branch_security_is_reported_never_changed(self):
        enc = PI.branch_token(PROJECT_ID, REPO_ID, "main")
        acl = [{"token": enc, "acesDictionary": {"d1": {"descriptor": "d1", "allow": PI.FORCE_PUSH, "deny": 0}}}]
        az = FakeAzure(acl=acl)
        code, lines = self.run_init(az, apply=True)
        line = self.item(lines, "branch security")
        self.assertIn("Build Service", line)
        self.assertIn("Force push", line)
        self.assertFalse([w for w in az.writes if "accesscontrol" in w[1]])

    def test_branch_security_not_readable_names_the_scope_and_the_manual_check(self):
        code, lines = self.run_init(FakeAzure(acl=None))
        line = self.item(lines, "branch security")
        self.assertIn("Security", line)
        self.assertIn("Branch security", line)

    def test_the_branch_token_encodes_each_name_as_utf16(self):
        self.assertEqual(PI.branch_token("p", "r", "sprint"), "repoV2/p/r/refs/heads/73007000720069006e007400")
        self.assertEqual(PI.branch_token("p", "r", "a/b"), "repoV2/p/r/refs/heads/6100/6200")

    def test_empty_project_values_are_named(self):
        rows = {n: "filled" for n in PI.project_value_rows()}
        rows["Lead"] = ""
        rows["Work tracker"] = PI.project_value_template()["Work tracker"]
        code, lines = self.run_init(FakeAzure(), clone=Clone(self, values=rows))
        line = self.item(lines, "project values")
        self.assertIn("Lead", line)
        self.assertIn("Work tracker", line)
        self.assertIn("✗", line)

    def test_path_rules_that_match_no_file_are_a_note_never_a_step_left(self):
        code, lines = self.run_init(FakeAzure(), clone=Clone(self, rule_paths=("src/**", "frontend/src/pages/**")))
        line = self.item(lines, "path rules")
        self.assertIn("frontend/src/pages/**", line)
        self.assertIn("!", line.split("[")[0])
        self.assertIn("no file yet", line)

    def test_the_team_is_the_leads_to_confirm(self):
        code, lines = self.run_init(FakeAzure(members=("The Lead",)), team_ok=None)
        line = self.item(lines, "team")
        self.assertIn("✗", line)
        self.assertIn("Project settings → Teams", line)
        asked = []
        az = FakeAzure(members=("The Lead", "Dev One"))
        PI.init(az, Clone(self).root, apply=True, setup=ok_setup, doctor_rows=no_doctor, out=lambda l: None, project="p",
                team_ok=lambda q: asked.append(q) or True, memory=self.memory)
        self.assertTrue(asked and "Dev One" in asked[0])
        code, lines = self.run_init(az, team_ok=None)            # confirmed once: kept until the roster changes
        self.assertIn("✓", self.item(lines, "team"))
        code, lines = self.run_init(FakeAzure(members=("The Lead", "Dev One", "Dev Two")), team_ok=None)
        self.assertIn("✗", self.item(lines, "team"))

    def test_an_unresolved_identity_is_named_by_its_tail_not_its_type(self):
        enc = PI.branch_token(PROJECT_ID, REPO_ID, "main")
        d = "Microsoft.IdentityModel.Claims.ClaimsIdentity;tenant\\lead@example.org"
        acl = [{"token": enc, "acesDictionary": {d: {"descriptor": d, "allow": PI.FORCE_PUSH, "deny": 0}}}]
        az = FakeAzure(acl=acl, refuse=("identities",))
        code, lines = self.run_init(az)
        line = self.item(lines, "branch security")
        self.assertIn("lead@example.org", line)
        self.assertNotIn("Microsoft.IdentityModel", line)

    def test_a_top_level_entry_the_guard_does_not_allow_is_named(self):
        clone = Clone(self)
        clone.write("notes/x.md", "x\n")
        code, lines = self.run_init(FakeAzure(), clone=clone)
        self.assertIn("notes", self.item(lines, "command guard"))

    def test_a_refused_token_names_the_scope_and_skips_azure(self):
        az = FakeAzure(refuse=("git/repositories",))
        code, lines = self.run_init(az)
        self.assertEqual(code, 1)
        code_scope = scopes.needed("Code", "lead")
        line = self.item(lines, code_scope)
        self.assertIn("✗", line)
        self.assertIn("tick «%s»" % code_scope, line)
        self.assertIn("not read: the token step above", self.item(lines, "repository"))
        self.assertNotIn("AZDO_PAT", "\n".join(lines))

    def test_the_token_step_shows_one_line_per_scope_of_the_leads_list(self):
        # item 30: the lead's token, probed live, one row per scope; all present → each ✓
        code, lines = self.run_init(FakeAzure())
        self.assertIn("✓", self.item(lines, "token"))
        for name in scopes.names("lead"):
            self.assertIn("✓", self.item(lines, name))
        code, lines = self.run_init(FakeAzure(refuse=("work/processes",)))
        line = self.item(lines, scopes.needed("Process", "lead"))
        self.assertIn("✗", line)
        self.assertIn("the token itself does not change", line)

    def test_no_current_sprint_names_the_command(self):
        code, lines = self.run_init(FakeAzure(), apply=True)
        self.assertIn("factory sprint-start", self.item(lines, "sprint"))

    def test_a_doctor_failure_fails_the_last_step(self):
        rows = lambda: [{"check": "token file", "status": doctor.FAIL, "found": "no file", "fix": "x"}]
        code, lines = self.run_init(FakeAzure(), doctor_rows=rows)
        self.assertIn("token file", self.item(lines, "doctor"))

    def test_the_project_value_template_is_the_kits_own_table(self):
        kit = os.path.dirname(_util.ROOT)
        self.assertEqual(list(PI.read_project_values(kit)), PI.project_value_rows())


class ProjectValues(unittest.TestCase):
    """.factory/PROJECT-VALUES.md holds the table; CLAUDE.md keeps the Answer language row, which every reply needs. One reader,
    from the product's root, for every caller (init's check, the inbox's Lead lookup)."""

    def test_the_values_come_from_their_own_file(self):
        clone = Clone(self, values={"Lead": "Nadia", "Answer language": "English"})
        self.assertEqual(dict(PI.read_project_values(clone.root)), {"Lead": "Nadia", "Answer language": "English"})

    def test_the_inline_row_is_seen_when_the_file_lacks_it(self):
        clone = Clone(self, values={"Lead": "Nadia"})
        clone.claude_md("Arabic, Arabic-Indic digits")
        rows = PI.read_project_values(clone.root)
        self.assertEqual(rows["Answer language"], "Arabic, Arabic-Indic digits")
        self.assertEqual(rows["Lead"], "Nadia")

    def test_a_missing_values_file_leaves_the_inline_row_and_init_names_the_file(self):
        clone = Clone(self)
        os.remove(os.path.join(clone.root, ".factory", "PROJECT-VALUES.md"))
        rows = PI.read_project_values(clone.root)
        self.assertEqual(list(rows), ["Answer language"])
        mark, text = PI.check_project_values(clone.root)
        self.assertEqual(mark, PI.LEFT_MARK)
        self.assertIn(".factory/PROJECT-VALUES.md", text)
        mark, text = PI.check_copy(clone.root)
        self.assertEqual(mark, PI.LEFT_MARK)
        self.assertIn(".factory/PROJECT-VALUES.md", text)

    def test_no_values_anywhere_reads_empty(self):
        self.assertEqual(dict(PI.read_project_values(_util.tempdir(self, "factory-none-"))), {})

    def test_a_filled_product_passes_and_the_fix_text_names_the_file(self):
        clone = Clone(self)
        self.assertEqual(PI.check_project_values(clone.root)[0], PI.OK_MARK)
        rows = {n: "filled" for n in PI.project_value_rows()}
        rows["Lead"] = ""
        mark, text = PI.check_project_values(Clone(self, values=rows).root)
        self.assertEqual(mark, PI.LEFT_MARK)
        self.assertIn(".factory/PROJECT-VALUES.md", text)
        self.assertNotIn("CLAUDE.md «Project values»", text)

    def test_an_inline_row_that_differs_from_the_file_is_named(self):
        clone = Clone(self)
        clone.claude_md("German")
        mark, text = PI.check_project_values(clone.root)
        self.assertEqual(mark, PI.LEFT_MARK)
        self.assertIn("Answer language", text)
        self.assertIn("CLAUDE.md", text)

    def test_claude_md_without_its_inline_row_is_named(self):
        clone = Clone(self)
        clone.claude_md(None)
        mark, text = PI.check_project_values(clone.root)
        self.assertEqual(mark, PI.LEFT_MARK)
        self.assertIn("Answer language", text)


class SprintStart(unittest.TestCase):
    def setUp(self):
        self.clone = Clone(self)
        self.memory = os.path.join(tempfile.mkdtemp(prefix="factory-mem-"), "sprint.json")
        self.addCleanup(shutil.rmtree, os.path.dirname(self.memory), True)

    def start(self, az, number="02", apply=False, **kw):
        return PI.sprint_start(az, self.clone.root, number, apply=apply, memory=self.memory, **kw)

    def test_without_dates_and_no_one_to_ask_it_refuses(self):
        with self.assertRaises(PI.Refused) as e:
            self.start(FakeAzure())
        self.assertIn("--start", str(e.exception))

    def test_it_asks_both_and_a_dry_run_creates_nothing(self):
        asked = []

        def ask(q):
            asked.append(q)
            return "2026-12-28" if "Start" in q else "10"
        az = FakeAzure()
        out = self.start(az, ask=ask)
        self.assertEqual(len(asked), 2)
        self.assertEqual(az.writes, [])
        self.assertEqual(out["iteration"], "Sprint 02")
        self.assertEqual((out["start"], out["finish"]), ("2026-12-28", "2027-01-06"))
        self.assertEqual(out["branch"], "sprint/02")
        self.assertFalse(out["applied"])

    def test_apply_creates_selects_and_cuts_and_a_second_run_keeps(self):
        az = FakeAzure()
        out = self.start(az, apply=True, start="2026-12-28", length=14)
        self.assertTrue(out["applied"])
        self.assertEqual(az.iterations[0]["name"], "Sprint 02")
        self.assertEqual(az.team, [az.iterations[0]["id"]])
        self.assertEqual(az.refs["refs/heads/sprint/02"], MAIN_SHA)
        n = len(az.writes)
        out = self.start(az, apply=True, start="2026-12-28", length=14)
        self.assertEqual(len(az.writes), n)
        self.assertTrue(all("kept" in s for s in out["steps"]), out["steps"])

    def test_the_lead_can_say_no_after_seeing_the_plan(self):
        az = FakeAzure()
        out = self.start(az, apply=True, start="2026-12-28", length=14, confirm=lambda q: False)
        self.assertEqual(az.writes, [])
        self.assertFalse(out["applied"])

    def test_overlapping_dates_are_refused(self):
        az = FakeAzure(iterations=[{"name": "Sprint 01", "id": "it-1", "start": "2026-12-14", "finish": "2026-12-30"}])
        with self.assertRaises(PI.Refused) as e:
            self.start(az, apply=True, start="2026-12-28", length=14)
        self.assertIn("Sprint 01", str(e.exception))
        self.assertEqual(az.writes, [])

    def test_an_existing_sprint_with_other_dates_is_never_changed(self):
        az = FakeAzure(iterations=[{"name": "Sprint 02", "id": "it-2", "start": "2027-01-04", "finish": "2027-01-15"}])
        with self.assertRaises(PI.Refused):
            self.start(az, apply=True, start="2026-12-28", length=14)
        self.assertEqual(az.writes, [])

    def test_the_length_used_is_offered_next_time_and_must_be_confirmed(self):
        self.start(FakeAzure(), apply=True, start="2026-12-28", length=12)
        asked = []

        def ask(q):
            asked.append(q)
            return "2027-01-11" if "Start" in q else ""         # Enter takes the shown length
        out = self.start(FakeAzure(), number="03", ask=ask)
        self.assertIn("12", asked[1])
        self.assertEqual(out["finish"], "2027-01-22")

    def test_finish_before_start_is_refused(self):
        with self.assertRaises(PI.Refused):
            self.start(FakeAzure(), start="2026-12-28", finish="2026-12-20")


class FakePrApi:
    def __init__(self, merge_status="succeeded", policies_ok=True, pr_exists=True):
        self.calls = []
        self.status = "active"
        self.merge_status = merge_status
        self.policies_ok = policies_ok
        self.pr_exists = pr_exists

    def repo_id(self, name):
        return REPO_ID

    def find_pr(self, repo, source, target):
        self.calls.append(("find", source, target))
        return 31 if self.pr_exists else None

    def create_pr(self, repo, body):
        self.calls.append(("create", body))
        self.pr_exists = True
        return 31

    def pr(self, pr_id):
        return {"pullRequestId": pr_id, "status": self.status, "mergeStatus": self.merge_status, "title": "Sync",
                "sourceRefName": "refs/heads/main", "targetRefName": "refs/heads/sprint/02",
                "lastMergeSourceCommit": {"commitId": MAIN_SHA}, "repository": {"id": REPO_ID, "project": {"id": PROJECT_ID}},
                "lastMergeCommit": {"commitId": "m" * 40}}

    def vote(self, repo, pr_id, vote):
        self.calls.append(("vote", vote))

    def evaluations(self, pr):
        cfg = {"isEnabled": True, "isBlocking": True,
               "type": {"id": gatekeeper.MERGE_STRATEGY_POLICY_TYPE, "displayName": "Require a merge strategy"},
               "settings": {"allowSquash": True, "allowNoFastForward": self.policies_ok}}
        return [{"configuration": cfg, "status": "approved"}]

    def complete(self, repo, pr_id, head, message, strategy="squash", delete_source=True):
        self.calls.append(("complete", strategy, delete_source))
        self.status = "completed"


class SyncPr(unittest.TestCase):
    def setUp(self):
        self.clone = Clone(self)

    def test_the_sync_completes_with_a_basic_merge_and_keeps_main(self):
        api = FakePrApi()
        out = PI.sync_pr(api, self.clone.root, "02", sleep=lambda s: None)
        self.assertIn(("complete", "noFastForward", False), api.calls)
        self.assertEqual(api.calls[0], ("find", "refs/heads/main", "refs/heads/sprint/02"))
        self.assertEqual(out["pr"], 31)

    def test_a_conflict_is_refused_with_the_sync_steps(self):
        with self.assertRaises(gatekeeper.Refused) as e:
            PI.sync_pr(FakePrApi(merge_status="conflicts"), self.clone.root, "02", sleep=lambda s: None)
        self.assertIn("factory sync", str(e.exception))

    def test_a_policy_that_refuses_a_basic_merge_is_refused(self):
        api = FakePrApi(policies_ok=False)
        with self.assertRaises(gatekeeper.Refused):
            PI.sync_pr(api, self.clone.root, "02", sleep=lambda s: None, policy_seconds=0)
        self.assertNotIn("complete", [c[0] for c in api.calls])

    def test_no_open_pr_needs_a_work_item_to_open_one(self):
        with self.assertRaises(gatekeeper.Refused) as e:
            PI.sync_pr(FakePrApi(pr_exists=False), self.clone.root, "02", sleep=lambda s: None)
        self.assertIn("--item", str(e.exception))
        api = FakePrApi(pr_exists=False)
        PI.sync_pr(api, self.clone.root, "02", item=3310, sleep=lambda s: None)
        created = [c[1] for c in api.calls if c[0] == "create"][0]
        self.assertEqual(created["workItemRefs"], [{"id": "3310"}])
        self.assertEqual((created["sourceRefName"], created["targetRefName"]), ("refs/heads/main", "refs/heads/sprint/02"))


class Cli(unittest.TestCase):
    def test_the_commands_are_wired(self):
        from factory import __main__ as M
        import inspect
        src = inspect.getsource(M.main)
        for cmd in ("\"init\"", "\"sprint-start\"", "\"sync-pr\""):
            self.assertIn(cmd, src)

    def test_release_is_its_own_command(self):
        from factory import __main__ as M
        import inspect
        self.assertNotIn('elif a.cmd == "release-prs":\n                _print(claims.release', inspect.getsource(M.main))


if __name__ == "__main__":
    unittest.main()
