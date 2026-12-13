"""publish, test-select, scope-check, verify, spec-check, pr-prep and the gates, with their negative fixtures."""
import json
import os
import subprocess
import tempfile
import unittest

import _util
from factory import boards as B
from factory import gates, prprep, publish, selection, spec_check, verify

FIX = _util.FIXTURES


def load(name):
    with open(os.path.join(FIX, name), encoding="utf-8") as f:
        return f.read()


class PublishTests(unittest.TestCase):
    def setUp(self):
        self.dir = _util.tempdir(self)
        self.b = B.FakeBoards(os.path.join(self.dir, "b.json"))
        self.feature = self.b.create("Feature", {"System.Title": "Cancel an order"})["id"]
        self.split = json.loads(load("split.json"))
        self.split["feature"] = self.feature

    def test_first_publish_creates_second_changes_nothing(self):
        r1 = publish.publish(self.b, self.split)
        self.assertEqual(sorted(v["action"] for v in r1.values()), ["created"] * 3)
        recorded = {k: v["rev"] for k, v in r1.items()}
        r2 = publish.publish(self.b, self.split, recorded)
        self.assertEqual(sorted(v["action"] for v in r2.values()), ["reused"] * 3)
        self.assertEqual(len(self.b.children(self.feature)), 3)

    def test_changed_payload_stops_and_writes_nothing(self):
        publish.publish(self.b, self.split)
        self.split["tasks"][0]["title"] = "a different title"
        self.split["tasks"].append(dict(self.split["tasks"][1], key="T9", title="new one"))
        with self.assertRaises(publish.PublishRefused) as cm:
            publish.publish(self.b, self.split)
        self.assertIn("reviewed amendment", str(cm.exception))
        self.assertEqual(len(self.b.children(self.feature)), 3)          # the new T9 was not created either

    def test_moved_revision_stops(self):
        r1 = publish.publish(self.b, self.split)
        k = self.split["tasks"][0]["key"]
        item = self.b.get(r1[k]["id"])
        self.b.update(item["id"], {"System.History": "a comment"}, item["rev"])
        with self.assertRaises(publish.PublishRefused) as cm:
            publish.publish(self.b, self.split, {kk: v["rev"] for kk, v in r1.items()})
        self.assertIn("changed since revision", str(cm.exception))

    def test_key_leaving_the_split_retires_idle_and_stops_on_claimed(self):
        r1 = publish.publish(self.b, self.split)
        dropped = self.split["tasks"].pop()
        r2 = publish.publish(self.b, self.split)
        self.assertEqual(r2[dropped["key"]]["action"], "retired")
        self.split["tasks"].append(dropped)                              # back again under the same key: never revived silently
        with self.assertRaises(publish.PublishRefused) as cm:
            publish.publish(self.b, self.split)
        self.assertIn("was retired", str(cm.exception))
        self.split["tasks"].pop()
        busy = self.split["tasks"][0]
        it = self.b.get(r1[busy["key"]]["id"])
        self.b.update(it["id"], {B.FIELD_CLAIM_PC: "dev1", "System.State": "Active"}, it["rev"])
        self.split["tasks"] = self.split["tasks"][1:]
        with self.assertRaises(publish.PublishRefused) as cm:
            publish.publish(self.b, self.split)
        self.assertIn("live claim", str(cm.exception))

    def test_invalid_split_refused(self):
        bad = json.loads(load("split.json"))
        bad["tasks"][0].pop("paths")
        bad["tasks"][1]["dependency_kind"] = "maybe"
        bad["tasks"][2]["depends_on"] = ["T404"]
        p = os.path.join(self.dir, "bad.json")
        with open(p, "w") as f:
            json.dump(bad, f)
        with self.assertRaises(publish.PublishRefused) as cm:
            publish.load_split(p)
        msg = str(cm.exception)
        for words in ("misses paths", "dependency kind maybe", "unknown key T404"):
            self.assertIn(words, msg)

    def test_a_split_that_leaves_the_developer_guessing_is_refused(self):
        # the lead's split is precise enough to code from: no plan comes back to him before the pull request
        cases = [("acceptance", "works properly", "names no AC-n"),
                 ("acceptance", "AC-1, AC-2 (TBD)", "open point"),
                 ("acceptance", "AC-1: the list shows the order etc.", "open point"),
                 ("acceptance", "AC-1 — which status? ask", "open point"),
                 ("description", "the API, if needed", "open point"),
                 ("paths", ["**"], "whole repository"),
                 ("assigned_to", None, "assigned to no one")]
        for field, value, words in cases:
            with self.subTest(field=field, value=value):
                bad = json.loads(load("split.json"))
                if value is None:
                    bad["tasks"][0].pop(field)
                else:
                    bad["tasks"][0][field] = value
                p = os.path.join(self.dir, "vague.json")
                with open(p, "w") as f:
                    json.dump(bad, f)
                with self.assertRaises(publish.PublishRefused) as cm:
                    publish.load_split(p)
                self.assertIn(words, str(cm.exception))
        good = json.loads(load("split.json"))
        good["feature"] = 7
        good["assigned_to"] = "dev3@example.com"                # a split-level owner covers a task with none
        good["tasks"][0].pop("assigned_to")
        p = os.path.join(self.dir, "good.json")
        with open(p, "w") as f:
            json.dump(good, f)
        self.assertEqual(len(publish.load_split(p)["tasks"]), 3)

    def test_html_and_tag_order_are_not_differences(self):
        self.assertEqual(publish._canon("System.Tags", "b; a"), publish._canon("System.Tags", "a;b"))
        self.assertEqual(publish._canon("System.Description", "<div>x<br>y</div>"), publish._canon("System.Description", "x\ny"))


class SelectionTests(unittest.TestCase):
    def setUp(self):
        self.cfg = json.loads(load("factory.json"))

    def sel(self, *changed):
        return selection.select(list(changed), self.cfg)

    def test_api_change_selects_its_tests_dependents_and_guards(self):
        s = self.sel("src/Orders.Domain/Order.cs")
        self.assertEqual(s["tests"], ["tests/Orders.Api.Tests", "tests/Orders.Data.Tests", "tests/Orders.Domain.Tests", "tests/Orders.Guards"])
        self.assertFalse(s["full"])

    def test_client_feature_change_selects_only_that_feature(self):
        s = self.sel("storefront/src/features/orders/CancelButton.tsx")
        self.assertEqual((s["tests"], s["client"], s["guards"]), ([], ["orders"], False))

    def test_shared_client_change_selects_all_client_tests(self):
        self.assertEqual(self.sel("storefront/src/shared/api/client.ts")["client"], ["*"])

    def test_impact_rule_and_uncertain_files(self):
        s = self.sel("contracts/orders.openapi.yaml")
        self.assertIn("tests/Orders.Api.Tests", s["tests"])
        self.assertEqual(s["client"], ["*"])
        self.assertFalse(s["full"])
        full = self.sel("Directory.Build.props")
        self.assertTrue(full["full"])
        self.assertEqual(len(full["tests"]), 4)

    def test_unmapped_code_file_is_full_and_docs_are_free(self):
        self.assertTrue(self.sel("tools/x.cs")["full"])
        self.assertEqual(self.sel("docs/adr/0001.md")["tests"], [])

    def test_scope(self):
        outside, prot = selection.scope(["src/Orders.Api/Cancel/A.cs", "src/Orders.Api/Program.cs", "AGENTS.md"],
                                        ["src/Orders.Api/Cancel/**"], ["AGENTS.md"])
        self.assertEqual(outside, ["src/Orders.Api/Program.cs", "AGENTS.md"])
        self.assertEqual(prot, ["AGENTS.md"])


class VerifyTests(unittest.TestCase):
    def test_counts_from_each_runner(self):
        self.assertEqual(verify.counts("Passed!  - Failed:     0, Passed:    12, Skipped:     1, Total:    13")["passed"], 12)
        self.assertEqual(verify.counts("Test summary: total: 9, failed: 1, succeeded: 8, skipped: 0")["failed"], 1)
        c = verify.counts(" Tests  2 failed | 30 passed (32)")
        self.assertEqual((c["passed"], c["failed"]), (30, 2))
        self.assertEqual(verify.counts("Ran 66 tests in 1.8s\n\nOK")["passed"], 66)
        self.assertEqual(verify.counts("nothing here")["found"], 0)

    def test_a_narrowed_client_run_keeps_the_clients_always_on_tests(self):
        cfg = {"verify": {"client_test": ["npm", "test", "--", "{files}"]},
               "client": {"root": "storefront/", "features": "storefront/src/pages/", "always": ["storefront/guards/"]}}
        narrowed = verify.plan_commands(cfg, {"tests": [], "client": ["orders"]}, "r")
        # the client's runner starts in its root, so the paths are relative to it
        self.assertEqual(narrowed[-1][1], ["npm", "test", "--", "src/pages/orders", "guards/"])
        whole = verify.plan_commands(cfg, {"tests": [], "client": ["*"]}, "r")
        self.assertEqual(whole[-1][1], ["npm", "test", "--"])         # the whole suite already holds them

    def test_a_fresh_worktree_installs_the_clients_packages_before_its_tests(self):
        cfg = {"verify": {"client_test": ["npm", "test", "--", "{files}"]},
               "client": {"root": "storefront/", "features": "storefront/src/pages/", "always": ["storefront/guards/"]}}
        fresh = verify.plan_commands(cfg, {"tests": [], "client": ["*"]}, "r", client_installed=False)
        self.assertEqual([label for label, _ in fresh], ["build client packages", "client *"])
        self.assertEqual(fresh[0][1], ["npm", "ci", "--prefix", "storefront", "--no-audit", "--no-fund"])
        installed = verify.plan_commands(cfg, {"tests": [], "client": ["*"]}, "r", client_installed=True)
        self.assertEqual([label for label, _ in installed], ["client *"])
        no_client = verify.plan_commands(cfg, {"tests": [], "client": []}, "r", client_installed=False)
        self.assertEqual(no_client, [])

    def test_run_writes_evidence_bound_to_the_tree(self):
        d = _util.tempdir(self)
        git = lambda *a: subprocess.run(["git"] + list(a), cwd=d, check=True, capture_output=True)
        git("init", "-q"); git("config", "user.email", "t@t"); git("config", "user.name", "t")
        with open(os.path.join(d, "factory.json"), "w") as f:
            f.write(load("factory.json"))
        with open(os.path.join(d, ".gitignore"), "w") as f:
            f.write(".verify/\n")
        git("add", "-A"); git("commit", "-qm", "base")
        base = subprocess.run(["git", "rev-parse", "HEAD"], cwd=d, capture_output=True, text=True).stdout.strip()
        os.makedirs(os.path.join(d, "src", "Orders.Api", "Cancel"))
        with open(os.path.join(d, "src", "Orders.Api", "Cancel", "A.cs"), "w") as f:
            f.write("class A {}")
        ran = []
        def runner(argv, cwd):
            ran.append(argv)
            return 0, "Passed!  - Failed:     0, Passed:     4, Skipped:     0, Total:     4"
        ev = verify.run(d, base, runner=runner)
        self.assertTrue(ev["ok"])
        self.assertEqual(ev["counts"]["passed"], 8)                 # the API tests and the guards
        self.assertEqual(ev["selection"]["tests"], ["tests/Orders.Api.Tests", "tests/Orders.Guards"])
        from factory.gitutil import tree_hash
        self.assertEqual(ev["tree"], tree_hash(d))
        with open(os.path.join(d, "src", "Orders.Api", "Cancel", "A.cs"), "a") as f:
            f.write("// changed")
        self.assertNotEqual(ev["tree"], tree_hash(d))
        ev2 = verify.run(d, base, runner=lambda argv, cwd: (0, "no summary"))
        self.assertFalse(ev2["ok"])                                   # a test command with no readable summary is not green


class SpecCheckTests(unittest.TestCase):
    def test_good_spec_passes(self):
        self.assertEqual(spec_check.check(load("spec_good.md")), [])
        self.assertEqual(spec_check.paths_of(load("spec_good.md")), ["src/Orders.Api/Cancel/**", "tests/Orders.Api.Tests/Cancel/**"])

    def test_an_acceptance_or_path_left_open_fails_the_story_spec(self):
        good = load("spec_good.md")
        vague = good.replace("## Acceptance\n", "## Acceptance\n- AC-9: the screen handles errors appropriately, etc.\n", 1)
        self.assertIn("## Acceptance\n- AC-9", vague)
        problems = spec_check.check(vague)
        self.assertTrue(any("open point" in p for p in problems), problems)
        whole = good.replace("## Paths\n", "## Paths\n- **\n", 1)
        self.assertTrue(any("whole repository" in p for p in spec_check.check(whole)))

    def test_bad_spec_lists_every_problem(self):
        problems = spec_check.check(load("spec_bad.md"), kind="defect")
        expected = ["missing section: Risks", "[NEEDS CLARIFICATION]", "does not say the date", "AC-2 has no scenario",
                    "names AC-7", "carry no @AC tag", "protected: src/Orders.Data/Migrations/**", "names no fail-first test",
                    "does not name what was searched"]
        for e in expected:
            self.assertTrue(any(e in p for p in problems), "%s not in %s" % (e, problems))


class PrPrepTests(unittest.TestCase):
    def ev(self):
        return {"tree": "a" * 40, "base": "b" * 40, "factory_release": "x", "selection": {"tests": ["t"], "client": [], "full": False},
                "commands": [{"label": "test t", "command": "dotnet test t", "exit": 0, "counts": {"passed": 3, "failed": 0, "skipped": 0}, "summary_found": True}]}

    def test_tests_section_regenerated_from_evidence(self):
        out = prprep.prepare(7, "Cancel endpoint", load("report.md"), self.ev())
        self.assertEqual(out["title"], "AB#7 Cancel endpoint")
        self.assertIn("3 passed", out["description"])
        self.assertNotIn("999 passed", out["description"])           # the report's own claim is replaced

    def test_missing_sections_and_long_text_refused_before_push(self):
        with self.assertRaises(prprep.PrepRefused):
            prprep.prepare(7, "x", "RESULT: ok", self.ev())
        with self.assertRaises(prprep.PrepRefused) as cm:
            prprep.prepare(7, "x", load("report.md") + "\n" + "word " * 900, self.ev())
        self.assertIn("over Azure's 4000", str(cm.exception))


class GateTests(unittest.TestCase):
    def setUp(self):
        self.cfg = json.loads(load("factory.json"))["data"]
        self.man = json.loads(load("migrations.manifest.json"))

    def test_migration_gate(self):
        mig = ["src/Orders.Data/Migrations/20261210_AddCancelledAt.cs", "src/Orders.Data/Migrations/OrdersDbModelSnapshot.cs",
               "src/Orders.Domain/Order.cs"]
        self.assertEqual(gates.migration_gate(mig, self.cfg, self.man), [])
        self.assertIn("model-only change", gates.migration_gate(["src/Orders.Domain/Order.cs"], self.cfg, self.man)[0])
        self.assertIn("no model change", gates.migration_gate(mig[:2], self.cfg, self.man)[0])
        self.assertIn("without the model snapshot", " ".join(gates.migration_gate([mig[0], mig[2]], self.cfg, self.man)))
        self.assertIn("no entry", " ".join(gates.migration_gate(mig, self.cfg, {"migrations": []})))

    def test_guard_manifest_fixtures(self):
        m = json.loads(load("guard-manifest.json"))
        react = ["storefront/src/features/orders/CancelButton.tsx"]
        all_ok = {g["name"]: "passed" for g in m["guards"]}
        not_migration = {k: v for k, v in all_ok.items() if not k.startswith("Migration")}
        self.assertEqual(gates.guard_manifest_check(m, react, not_migration), [])                  # React PR: migration guards n/a
        mig = ["src/Orders.Data/Migrations/20261210_AddCancelledAt.cs"]
        omitted = {k: v for k, v in all_ok.items() if k != "MigrationGeneratorCheck"}
        self.assertIn("MigrationGeneratorCheck", gates.guard_manifest_check(m, mig, omitted)[0])      # generator check omitted
        model_only = ["src/Orders.Domain/Order.cs"]
        self.assertTrue(gates.guard_manifest_check(m, model_only, not_migration))                     # applies without a migration file
        no_comparator = {k: v for k, v in all_ok.items() if k != "GuardManifestAgreement"}
        self.assertIn("agreement test", " ".join(gates.guard_manifest_check(m, react, no_comparator)))
        failed = dict(all_ok, DependencyGraphTests="failed")
        self.assertIn("guard DependencyGraphTests failed", gates.guard_manifest_check(m, react, failed))

    def test_deploy_gate_order_receipts_and_rollback(self):
        d = _util.tempdir(self)
        art = os.path.join(d, "art"); os.makedirs(art)
        with open(os.path.join(art, "orders-api.zip"), "wb") as f:
            f.write(b"bits")
        import hashlib
        man = {"artifact_type": "build-manifest", "schema_version": 1, "version": "1.8.0-rc.3", "commit": "c" * 40, "tree": "t" * 40,
               "artifacts": [{"name": "orders-api.zip", "sha256": hashlib.sha256(b"bits").hexdigest()}], "full_suite_run": "run-77"}
        mp = os.path.join(d, "manifest.json")
        with open(mp, "w") as f:
            json.dump(man, f)
        rc = os.path.join(d, "receipts")
        self.assertEqual(gates.deploy_check(mp, "test", rc, art), [])
        self.assertIn("no test receipt", gates.deploy_check(mp, "sit", rc, art)[0])
        gates.write_receipt(mp, "test", rc)
        self.assertEqual(gates.deploy_check(mp, "sit", rc, art), [])
        with open(os.path.join(art, "orders-api.zip"), "wb") as f:
            f.write(b"tampered")
        self.assertIn("differs from the manifest", gates.deploy_check(mp, "sit", rc, art)[0])
        for env in ("sit", "qa", "uat", "preprod"):
            gates.write_receipt(mp, env, rc)
        self.assertIn("change record", gates.deploy_check(mp, "prod", rc)[0])
        self.assertEqual(gates.deploy_check(mp, "prod", rc, change_record="CR-1"), [])
        prod = gates.write_receipt(mp, "prod", rc, change_record="CR-1")
        self.assertIn("authorization", gates.deploy_check(mp, "prod", rc, mode="rollback", authorization={"role": "developer", "by": "x", "reason": "y"})[0])
        auth = {"role": "lead", "by": "lead", "reason": "defect in cancel", "checkpoint": prod["id"]}
        self.assertEqual(gates.deploy_check(mp, "prod", rc, mode="rollback", authorization=auth), [])
        bad = dict(man, full_suite_run="")
        with open(mp, "w") as f:
            json.dump(bad, f)
        self.assertTrue(any("full-suite" in p for p in gates.deploy_check(mp, "test", rc)))


if __name__ == "__main__":
    unittest.main()
