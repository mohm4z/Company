"""verify's steps, the selection's graph and inventory, the evidence artifacts, and the boundary check."""
import json
import os
import subprocess
import unittest

import _util
from factory import boundary, evidence, gitutil, policy, selection, verify

PASS = "Passed!  - Failed: 0, Passed: 2, Skipped: 0, Total: 2"


def git(cwd, *a):
    return subprocess.run(["git"] + list(a), cwd=cwd, check=True, capture_output=True, text=True).stdout.strip()


def write(root, rel, text):
    path = os.path.join(root, *rel.split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


class Tree(unittest.TestCase):
    def setUp(self):
        self.d = _util.tempdir(self, "factory-verify-")
        git(self.d, "init", "-q"); git(self.d, "config", "user.email", "t@t"); git(self.d, "config", "user.name", "t")
        with open(os.path.join(_util.FIXTURES, "factory.json"), encoding="utf-8") as f:
            self.cfg = json.load(f)
        self.save_cfg()
        write(self.d, ".gitignore", ".verify/\n")
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A {}\n")
        git(self.d, "add", "-A"); git(self.d, "commit", "-qm", "base")
        self.base = git(self.d, "rev-parse", "HEAD")

    def save_cfg(self):
        write(self.d, "factory.json", json.dumps(self.cfg))


class Steps(Tree):
    def test_a_conflict_marker_stops_the_run_and_every_later_step_is_skipped(self):
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A {}\n<<<<<<< HEAD\nx\n=======\ny\n>>>>>>> b\n")
        ran = []
        ev = verify.run(self.d, self.base, runner=lambda argv, cwd: (ran.append(argv), (0, PASS))[1])
        self.assertFalse(ev["ok"])
        self.assertEqual(ev["red"], "conflict markers")
        self.assertEqual(ran, [])
        self.assertTrue(all(c.get("skipped") for c in ev["commands"][1:]))
        self.assertIn("skipped", verify.tests_section(ev))

    def test_a_red_build_skips_the_tests(self):
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A { }\n")
        ev = verify.run(self.d, self.base, runner=lambda argv, cwd: (1, "error CS0001") if "build" in argv else (0, PASS))
        self.assertEqual(ev["red"], "build")
        tests = [c for c in ev["commands"] if c["label"].startswith("test ")]
        self.assertTrue(tests and all(c.get("skipped") for c in tests))

    def test_the_lint_counts_may_only_go_down(self):
        self.cfg["verify"]["lint"] = {"command": ["npx", "eslint", "-f", "json"], "baseline": "eslint-baseline.json"}
        self.save_cfg()
        write(self.d, "eslint-baseline.json", json.dumps({"storefront/a.ts": 2, "storefront/b.ts": 1}))
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A { }\n")
        report = lambda n_a, n_b: json.dumps([{"filePath": os.path.join(self.d, "storefront", "a.ts"), "errorCount": n_a, "warningCount": 0},
                                              {"filePath": os.path.join(self.d, "storefront", "b.ts"), "errorCount": n_b, "warningCount": 0}])
        up = verify.run(self.d, self.base, runner=lambda argv, cwd: (1, report(3, 1)) if "eslint" in argv else (0, PASS))
        self.assertEqual(up["red"], "lint")
        self.assertIn("storefront/a.ts 2→3", [c for c in up["commands"] if c["label"] == "lint"][0]["note"])
        down = verify.run(self.d, self.base, runner=lambda argv, cwd: (1, report(1, 1)) if "eslint" in argv else (0, PASS))
        self.assertTrue(down["ok"], down.get("red"))

    def test_an_unrun_client_file_is_run_once_more(self):
        self.cfg["verify"]["client_test"] = ["npm", "test", "--", "--maxWorkers=4", "--reporter=json", "--outputFile={report}", "{files}"]
        self.save_cfg()
        write(self.d, "storefront/src/features/orders/x.ts", "export const x = 1\n")
        calls = []

        def runner(argv, cwd):
            calls.append(argv)
            if argv[0] != "npm":
                return 0, PASS
            out = [a.split("=", 1)[1] for a in argv if a.startswith("--outputFile=")][0]
            os.makedirs(os.path.dirname(out), exist_ok=True)
            rerun = out.endswith("rerun.json")
            res = [{"name": "/r/storefront/src/features/orders/x.test.ts", "status": "passed",
                    "assertionResults": [{"status": "passed"}]}]
            if not rerun:
                res.append({"name": "/r/storefront/src/features/orders/y.test.ts", "status": "failed", "assertionResults": []})
            else:
                res = [{"name": "/r/storefront/src/features/orders/y.test.ts", "status": "passed",
                        "assertionResults": [{"status": "passed"}, {"status": "passed"}]}]
            with open(out, "w") as f:
                json.dump({"testResults": res}, f)
            return (1 if not rerun else 0), ""
        os.makedirs(os.path.join(self.d, "storefront", "node_modules"))
        ev = verify.run(self.d, self.base, runner=runner)
        client = [c for c in ev["commands"] if c["label"].startswith("client ")][0]
        self.assertTrue(ev["ok"], ev.get("red"))
        self.assertIn("1 file(s) unrun", client["note"])
        self.assertEqual(client["counts"]["passed"], 3)

    def client_build(self, build_exit):
        self.cfg["verify"]["client_build"] = ["npm", "--prefix", "storefront", "run", "build"]
        self.save_cfg()
        write(self.d, "storefront/src/features/orders/x.ts", "export const x = 1\n")
        os.makedirs(os.path.join(self.d, "storefront", "node_modules"))
        vitest = " Test Files  1 passed (1)\n      Tests  2 passed (2)"
        runner = lambda argv, cwd: (0, PASS) if argv[0] != "npm" else \
            (build_exit, "vite v5 building for production...\n✓ built in 3.1s") if "build" in argv else (0, vitest)
        return verify.run(self.d, self.base, runner=runner)

    def test_a_client_build_is_counted_by_its_exit_never_by_a_test_summary(self):
        ev = self.client_build(0)
        self.assertTrue(ev["ok"], ev.get("red"))
        self.assertIn("build client", [c["label"] for c in ev["commands"]])
        self.assertNotIn("UNVERIFIED", verify.tests_section(ev))

    def test_a_red_client_build_is_red(self):
        ev = self.client_build(1)
        self.assertFalse(ev["ok"])
        self.assertEqual(ev["red"], "build client")

    def test_a_client_feature_folder_named_build_is_still_a_test(self):
        self.assertTrue(verify.is_test("client build"))
        self.assertFalse(verify.is_test("build client"))

    def test_the_evidence_names_the_tree_on_disk_where_the_product_does_not_ignore_verify(self):
        write(self.d, ".gitignore", "")
        git(self.d, "add", "-A"); git(self.d, "commit", "-qm", "no ignore")
        self.base = git(self.d, "rev-parse", "HEAD")
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A { }\n")
        ev = verify.run(self.d, self.base, runner=lambda argv, cwd: (0, PASS))
        self.assertTrue(ev["ok"], ev.get("red"))
        write(self.d, ".verify/report.md", "RESULT\n")
        self.assertEqual(ev["tree"], gitutil.tree_hash(self.d))
        self.assertEqual([f for f in ev["changed"] if f.startswith(".verify/")], [])
        self.assertEqual(git(self.d, "status", "--porcelain", "--", ".verify"), "")

    def test_a_client_command_without_a_worker_bound_is_red(self):
        self.cfg["verify"]["client_test"] = ["npm", "test", "--", "{files}"]
        self.save_cfg()
        write(self.d, "storefront/src/features/orders/x.ts", "export const x = 1\n")
        ev = verify.run(self.d, self.base, runner=lambda argv, cwd: (0, PASS))
        self.assertEqual(ev["red"], "client worker bound")

    def test_a_vulnerable_package_report_is_red_on_a_developer_pc(self):
        self.cfg["verify"]["vuln"] = [{"command": ["dotnet", "list", "package", "--vulnerable"],
                                       "fail_when": "has the following vulnerable packages"}]
        self.save_cfg()
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A { }\n")
        ev = verify.run(self.d, self.base, runner=lambda argv, cwd: (0, "Project X has the following vulnerable packages")
                        if "--vulnerable" in argv else (0, PASS))
        self.assertEqual(ev["red"], "vuln 1")

    def test_at_base_proves_the_new_test_fails_there(self):
        write(self.d, "tests/Orders.Api.Tests/Cancel/T.cs", "class T {}\n")
        write(self.d, "src/Orders.Api/Cancel/A.cs", "class A { int x; }\n")
        git(self.d, "add", "-A"); git(self.d, "commit", "-qm", "change")

        def runner(argv, cwd):
            at_base = not os.path.exists(os.path.join(cwd, "src", "Orders.Api", "Cancel", "A.cs")) or \
                "int x" not in open(os.path.join(cwd, "src", "Orders.Api", "Cancel", "A.cs")).read()
            if "test" in argv and at_base:
                return 1, "Failed!  - Failed: 1, Passed: 1, Skipped: 0, Total: 2"
            return 0, PASS
        ev = verify.run(self.d, self.base, runner=runner, at_base_mode="tests")
        self.assertTrue(ev["ok"])
        self.assertEqual(ev["at_base"]["copied"], ["tests/Orders.Api.Tests/Cancel/T.cs"])
        self.assertTrue(ev["at_base"]["fail_first"])
        self.assertIn("fail-first proved", verify.tests_section(ev))
        self.assertEqual(git(self.d, "worktree", "list").count("\n"), 0)      # the temporary worktree is gone


class Selection(Tree):
    def test_a_deleted_file_selects_the_full_suite(self):
        sel = selection.select([], self.cfg, deleted=["src/Orders.Api/Cancel/A.cs"])
        self.assertTrue(sel["full"])
        self.assertFalse(selection.select([], self.cfg, deleted=["docs/old.md"])["full"])

    def test_a_directory_build_file_is_doubt(self):
        self.assertTrue(selection.select(["src/Directory.Build.targets"], self.cfg)["full"])

    def test_depends_on_is_read_from_project_references(self):
        projects = {"A": {"path": "src/A/", "tests": ["tests/A.Tests"]}, "B": {"path": "src/B/", "tests": ["tests/B.Tests"]}}
        write(self.d, "src/B/B.csproj", '<Project><ItemGroup><ProjectReference Include="..\\A\\A.csproj" /></ItemGroup></Project>')
        write(self.d, "src/A/A.csproj", "<Project/>")
        self.assertEqual(selection.project_graph(self.d, projects)["B"]["depends_on"], ["A"])
        sel = selection.select(["src/A/X.cs"], {"projects": projects}, worktree=self.d)
        self.assertEqual(sel["tests"], ["tests/A.Tests", "tests/B.Tests"])

    def test_the_inventory_compares_the_solution_with_factory_json(self):
        write(self.d, "Orders.slnx", '<Solution><Project Path="tests/Orders.Api.Tests/Orders.Api.Tests.csproj" />'
                                     '<Project Path="tests/Stray.Tests/Stray.Tests.csproj" /></Solution>')
        for p in ("Orders.Api.Tests", "Stray.Tests"):
            write(self.d, "tests/%s/%s.csproj" % (p, p), '<Project><PackageReference Include="Microsoft.NET.Test.Sdk" /></Project>')
        problems = selection.inventory(self.d, self.cfg)
        self.assertTrue(any("tests/stray.tests is in the solution" in p for p in problems))
        self.assertTrue(any("factory.json names the tests tests/orders.domain.tests" in p for p in problems))

    def test_a_shared_client_file_selects_the_features_that_import_it(self):
        write(self.d, "storefront/src/shared/money.ts", "export const m = 1\n")
        write(self.d, "storefront/src/features/orders/view.tsx", "import { m } from '../../shared/money'\n")
        sel = selection.select(["storefront/src/shared/money.ts"], self.cfg, worktree=self.d)
        self.assertEqual(sel["client"], ["orders"])
        write(self.d, "storefront/src/main.tsx", "import { m } from './shared/money'\n")
        self.assertEqual(selection.select(["storefront/src/shared/money.ts"], self.cfg, worktree=self.d)["client"], ["*"])


class Evidence(unittest.TestCase):
    def test_the_last_artifact_is_the_answer(self):
        text = 'draft {"artifact_type": "verify-verdict", "verdict": "x"} then {"artifact_type": "verify-verdict", "verdict": "y"}'
        self.assertEqual(evidence.find_artifact(text)["verdict"], "y")

    def test_a_verdict_has_exactly_its_keys(self):
        v = {"artifact_type": "verify-verdict", "schema_version": 1, "item": 7, "claimsChecked": 3, "discrepancies": [],
             "missingFromReport": [], "verdict": "matches"}
        self.assertEqual(evidence.schema_errors(v), [])
        self.assertIn("keys not in the schema: note", evidence.schema_errors(dict(v, note="x")))
        self.assertTrue(evidence.schema_errors(dict(v, claimsChecked=True)))
        self.assertTrue(evidence.schema_errors(dict(v, verdict="fine")))
        self.assertTrue(evidence.schema_errors(dict(v, discrepancies=[{"claim": "c"}], verdict="does-not-match")))

    def test_refute_verdicts_cover_one_to_n(self):
        r = {"artifact_type": "refute-verdicts", "schema_version": 1, "item": 7, "findings": 2,
             "verdicts": [{"index": 1, "verdict": "confirmed"}, {"index": 2, "verdict": "refuted"}]}
        self.assertEqual(evidence.schema_errors(r), [])
        self.assertTrue(evidence.schema_errors(dict(r, verdicts=[{"index": 0, "verdict": "confirmed"}, {"index": 2, "verdict": "refuted"}])))
        self.assertTrue(evidence.schema_errors(dict(r, verdicts=[{"index": 1, "verdict": "confirmed"}])))

    def test_the_run_result_is_made_from_the_journal(self):
        res = evidence.task_run_result(7, {"fix_rounds": [1], "seats": [{"stage": "hunt"}]}, {"counts": {"passed": 4}})
        self.assertEqual((res["fix_rounds"], res["tests"]["passed"]), (1, 4))


class Boundary(unittest.TestCase):
    def test_ids_dates_and_board_ids_are_matched_and_stripped(self):
        d = _util.tempdir(self, "factory-boundary-")
        write(d, "src/Movement.cs", "public sealed class MovementPermit { }\n")
        write(d, "db/create.sql", "CREATE TABLE LPMS_GATES (ID NUMBER);\n")
        ids = boundary.identifiers(d)
        self.assertEqual(ids, ["LPMS_GATES", "MovementPermit"])
        text = "a generic line\nthe MovementPermit row\non ٢٠٢٦-١٢-١١ we met\nsee miro.com/app/board/uXjVabcd=/\nend\n"
        self.assertEqual(boundary.check(text, ids)["matches"], 4)
        out, removed, cut = boundary.strip(text, ids)
        self.assertEqual((out, removed, cut), ("a generic line\nend\n", 3, 0))
        self.assertEqual(boundary.check(out, ids)["matches"], 0)
        self.assertEqual(boundary.check("MovementPermits", ids)["matches"], 0)     # whole tokens only

    def test_a_research_call_with_a_date_is_not_sent(self):
        d = policy._identifier_check({"query": "release notes 2026-12-11"}, {"identifiers": []})
        self.assertEqual(d.decision, policy.DENY)


if __name__ == "__main__":
    unittest.main()
