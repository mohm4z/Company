"""The guard's policy: an allowed and a denied case per role profile, and the refusals the Authority check names."""
import unittest

import _util
from factory import policy


class PolicyTests(unittest.TestCase):
    def setUp(self):
        self.sb = _util.Sandbox()
        self.b = dict(self.sb.binding)

    def tearDown(self):
        self.sb.close()

    def decide(self, tool, tin, agent_type=None, binding="default", model=None):
        b = self.b if binding == "default" else binding
        return policy.decide(self.sb.event(tool, tin, agent_type), b, agent_def_model=model)

    def assertAllowed(self, d):
        self.assertEqual(d.decision, policy.ALLOW, d.reason)

    def assertDenied(self, d, words=""):
        self.assertEqual(d.decision, policy.DENY, d.reason)
        if words:
            self.assertIn(words, d.reason)

    # ---- the writer ----
    def test_coder_writes_inside_its_paths_and_needs_its_claim(self):
        d = self.decide("Edit", {"file_path": self.sb.path("src/Orders.Api/Cancel/CancelOrder.cs")})
        self.assertAllowed(d)
        self.assertTrue(d.needs_claim)

    def test_coder_write_outside_paths_refused(self):
        self.assertDenied(self.decide("Write", {"file_path": self.sb.path("src/Orders.Api/Payments/Pay.cs")}), "outside the item's paths")

    def test_write_outside_worktree_refused(self):
        self.assertDenied(self.decide("Write", {"file_path": "C:/Windows/x.txt"}), "outside the worktree")

    def test_dot_dot_escape_refused(self):
        self.assertDenied(self.decide("Write", {"file_path": self.sb.path("src/Orders.Api/Cancel/../../../../x.cs")}), "outside")

    def test_protected_paths_refused_even_inside_item_paths(self):
        self.b["paths"] = ["**"]
        for rel in ["src/Orders.Api/Migrations/2026_Init.cs", "AGENTS.md", ".claude/settings.json", "pipelines/pr.yml",
                    "tests/Orders.Guards/GuardTests.cs", ".verify/evidence.json", "factory.json", ".git/config"]:
            with self.subTest(rel=rel):
                self.assertDenied(self.decide("Edit", {"file_path": self.sb.path(rel)}), "protected")

    def test_secret_read_refused(self):
        self.assertDenied(self.decide("Read", {"file_path": self.sb.path(".secrets/pilot.env")}), "secret")
        self.assertDenied(self.decide("Bash", {"command": "cat config/app.env"}), "secret")

    def test_bash_build_and_test_allowed(self):
        d = self.decide("Bash", {"command": "dotnet test tests/Orders.Api.Tests --filter Cancel && git status"})
        self.assertAllowed(d)
        self.assertTrue(d.needs_claim)

    def test_push_refused_however_wrapped(self):
        for cmd in ["git push", "git status && git push origin HEAD", "bash -c 'git push'", "echo $(git push)",
                    "env X=1 git push", "timeout 9 git push -f"]:
            with self.subTest(cmd=cmd):
                self.assertDenied(self.decide("Bash", {"command": cmd}), "git push")

    def test_deployment_and_network_commands_refused(self):
        for cmd, word in [("curl -X POST http://h", "curl"), ("az pipelines run --name x", "az"), ("kubectl apply -f a", "kubectl"),
                          ("npx some-tool", "npx"), ("dotnet ef migrations add X", "launcher"), ("dotnet ef database update", "launcher"),
                          ("factory publish split.json", "person"), ("factory claim 7", "person"), ("pwsh -c x", "pwsh"),
                          ("factory open-pr 7 --pc dev1", "person"),
                          ("factory merge 41", "person"), ("factory finish 7 --pc dev1", "person"),
                          ("factory start 7 --pc dev1 --repo .", "person"), ("factory resume 7 --pc dev1", "person"), ("factory doctor", "person"), ("factory request mail.txt", "person")]:
            with self.subTest(cmd=cmd):
                self.assertDenied(self.decide("Bash", {"command": cmd}), word)

    def test_redirection_and_mutating_commands_are_path_checked(self):
        self.assertDenied(self.decide("Bash", {"command": "echo x > src/Other/a.cs"}), "outside the item's paths")
        self.assertDenied(self.decide("Bash", {"command": "rm -rf src/Orders.Api"}), "outside the item's paths")
        self.assertDenied(self.decide("Bash", {"command": "cp a.cs ../../elsewhere.cs"}), "outside")
        self.assertDenied(self.decide("Bash", {"command": "sed -i s/a/b/ src/Orders.Api/Program.cs"}), "outside the item's paths")
        self.assertAllowed(self.decide("Bash", {"command": "echo x > src/Orders.Api/Cancel/notes.txt"}))
        self.assertAllowed(self.decide("Bash", {"command": "dotnet build 2>&1 > /dev/null"}))

    def test_inline_code_refused(self):
        self.assertDenied(self.decide("Bash", {"command": "python -c \"open('x','w')\""}), "inline")
        self.assertDenied(self.decide("Bash", {"command": "node -e 'x'"}), "inline")
        self.assertDenied(self.decide("Bash", {"command": "python <<EOF\nprint(1)\nEOF"}), "here-document")

    def test_unreadable_command_refused(self):
        self.assertDenied(self.decide("Bash", {"command": "echo 'unclosed"}), "cannot be read")

    def test_cd_outside_worktree_refused(self):
        self.assertDenied(self.decide("Bash", {"command": "cd C:/ && ls"}), "cd outside")

    def test_dangerous_assignment_refused(self):
        self.assertDenied(self.decide("Bash", {"command": "GIT_DIR=/other git status"}), "GIT_DIR")

    def test_unknown_tool_refused(self):
        self.assertDenied(self.decide("SomeNewTool", {}), "unknown tool")
        self.assertDenied(self.decide("PowerShell", {"command": "ls"}), "unknown tool")

    def test_mcp_method_off_the_list_refused(self):
        self.assertAllowed(self.decide("mcp__azure-devops__wit_get_work_item", {"id": 1}))
        self.assertDenied(self.decide("mcp__azure-devops__wit_update_work_item", {"id": 1}), "off the coder profile's list")
        self.assertDenied(self.decide("mcp__azure-devops__repo_create_pull_request", {}), "off the")
        self.assertDenied(self.decide("mcp__slack__send_message", {}), "off the")

    def test_research_tools_only_in_research_profile(self):
        self.assertDenied(self.decide("WebSearch", {"query": "ef core"}), "research profile")
        self.assertDenied(self.decide("mcp__microsoft-learn__search", {"query": "ef core"}), "research profile")

    def test_agents_checked_by_effective_model(self):
        self.assertAllowed(self.decide("Agent", {"subagent_type": "pr-reviewer", "model": "sonnet"}))
        self.assertDenied(self.decide("Agent", {"subagent_type": "pr-reviewer", "model": "opus"}), "runs sonnet")
        self.assertDenied(self.decide("Agent", {"subagent_type": "pr-reviewer"}, model="haiku"), "runs sonnet")
        self.assertDenied(self.decide("Agent", {"subagent_type": "critic"}), "may not start")
        self.assertDenied(self.decide("Agent", {"subagent_type": "Explore", "model": "fable"}), "Fable")

    def test_revoked_session_writes_nothing(self):
        self.b["_revoked"] = "claim lost"
        self.assertDenied(self.decide("Read", {"file_path": self.sb.path("a.cs")}), "lost")

    # ---- the subagents inside the writer's session ----
    def test_spec_writer_subagent_held_to_its_folder(self):
        self.assertAllowed(self.decide("Write", {"file_path": self.sb.path("specs/F1/tasks/101/SPEC.md")}, agent_type="factory:spec-writer"))
        self.assertDenied(self.decide("Write", {"file_path": self.sb.path("src/Orders.Api/Cancel/a.cs")}, agent_type="spec-writer"), "outside the item's paths")
        self.assertDenied(self.decide("Bash", {"command": "ls"}, agent_type="spec-writer"), "runs no commands")

    def test_pr_reviewer_reads_only(self):
        self.assertAllowed(self.decide("Read", {"file_path": self.sb.path("src/a.cs")}, agent_type="pr-reviewer"))
        self.assertDenied(self.decide("Edit", {"file_path": self.sb.path("src/Orders.Api/Cancel/a.cs")}, agent_type="pr-reviewer"), "writes nothing")

    def test_unknown_subagent_refused(self):
        self.assertDenied(self.decide("Read", {"file_path": self.sb.path("a")}, agent_type="general-purpose"), "no profile")

    def test_subagent_not_hosted_refused(self):
        self.assertDenied(self.decide("Read", {"file_path": self.sb.path("a")}, agent_type="critic"), "not allowed in a coder session")

    # ---- every other profile, as its own session ----
    def per_profile(self, profile, cls, allowed, denied, **extra):
        b = dict(self.b, profile=profile, **extra)
        b["class"] = cls
        a = policy.decide(self.sb.event(*allowed), b)
        self.assertEqual(a.decision, policy.ALLOW, "%s allowed case: %s" % (profile, a.reason))
        d = policy.decide(self.sb.event(*denied), b)
        self.assertEqual(d.decision, policy.DENY, "%s denied case: %s" % (profile, d.reason))

    def test_the_contract_is_written_only_on_the_items_own_docs_branch(self):
        p = self.sb.path
        write = ("Write", {"file_path": p("contracts/orders.openapi.json")})
        for branch, allowed in (("docs/%d-cancel-design" % self.b["item"], True), ("docs/9999-other-design", False),
                                ("feature/%d-cancel-design" % self.b["item"], False), ("docs/design-F1", False)):
            b = dict(self.b, profile="solution-architect", branch=branch, **{"class": "D"})
            with self.subTest(branch=branch):
                self.assertEqual(policy.decide(self.sb.event(*write), b).decision, policy.ALLOW if allowed else policy.DENY)

    def test_each_profile_has_an_allowed_and_a_denied_case(self):
        p = self.sb.path
        self.per_profile("business-analyst", "D", ("Write", {"file_path": p("docs/specs/cancel/story.md")}), ("Write", {"file_path": p("src/a.cs")}))
        self.per_profile("domain-check", "D", ("Read", {"file_path": p("docs/specs/cancel/story.md")}), ("Write", {"file_path": p("docs/specs/x.md")}))
        self.per_profile("solution-architect", "D", ("Write", {"file_path": p("docs/adr/0007-cancel.md")}), ("Write", {"file_path": p("contracts/orders.yaml")}))
        self.per_profile("solution-architect", "D", ("Write", {"file_path": p("contracts/orders.yaml")}), ("WebFetch", {"url": "https://learn.microsoft.com"}),
                         branch="docs/%d-cancel-design" % self.b["item"])
        self.per_profile("work-item-splitter", "D", ("Write", {"file_path": p("specs/F1/split/split.json")}), ("mcp__azure-devops__wit_create_work_item", {}))
        self.per_profile("lead-assistant", "D", ("mcp__azure-devops__repo_list_pull_requests", {}), ("Bash", {"command": "git status"}))
        self.per_profile("critic", "R", ("Read", {"file_path": p("src/a.cs")}), ("Edit", {"file_path": p("src/a.cs")}))
        self.per_profile("security-reviewer", "R", ("Grep", {"pattern": "x"}), ("Bash", {"command": "ls"}))
        self.per_profile("qa-verifier", "T", ("Write", {"file_path": p(".verify/r1/report.json")}), ("Write", {"file_path": p(".verify/r2/report.json")}))
        self.per_profile("qa-verifier", "T", ("Bash", {"command": "dotnet test tests/E2E"}), ("Bash", {"command": "git commit -m x"}))
        self.per_profile("research", "D", ("WebSearch", {"query": "EF Core expand contract migrations"}), ("WebSearch", {"query": "contoso-orders cancel"}))
        self.per_profile("research", "D", ("mcp__microsoft-learn__search", {"q": "Polly retry"}), ("mcp__microsoft-learn__search", {"q": "OrdersDb schema"}))
        self.per_profile("spec-writer", "D", ("Write", {"file_path": p("specs/F1/tasks/101/plan.md")}), ("Write", {"file_path": p("specs/F1/tasks/102/plan.md")}))

    def test_unbound_session_reads_only(self):
        self.assertAllowed(self.decide("Read", {"file_path": self.sb.path("a.cs")}, binding=None))
        self.assertAllowed(self.decide("Bash", {"command": "git log -3"}, binding=None))
        self.assertDenied(self.decide("Edit", {"file_path": self.sb.path("a.cs")}, binding=None), "writes nothing")
        self.assertDenied(self.decide("Bash", {"command": "dotnet build"}, binding=None), "command list")

    def test_read_method_classifier(self):
        self.assertTrue(policy.is_read_method("wit_get_work_items_batch_by_ids"))
        self.assertTrue(policy.is_read_method("repo_list_pull_requests_by_repo"))
        self.assertFalse(policy.is_read_method("wit_update_work_item"))
        self.assertFalse(policy.is_read_method("repo_create_branch"))
        self.assertFalse(policy.is_read_method("pipelines_run_pipeline"))




class BypassBatteryTests(unittest.TestCase):
    """Shell forms that hide a push, a network call, a new package or a write outside the item, each refused for the coder;
    the everyday commands beside them allowed. A first guard elsewhere missed 12 of 15 such forms (wrappers, -C, eval)."""
    MUST_DENY = [
        "git push origin HEAD", "bash -c 'git push origin HEAD'", 'sh -c "git push"', "cd .. && git push", "git -C .. push",
        "env GIT_DIR=x git push", "FOO=1 git push", "timeout 5 git push", "echo hi; git push", "echo hi && git push --force",
        "(git push)", "echo $(git push)", "echo `git push`", "git -c alias.p=push p", "git --git-dir=../x/.git push",
        'powershell -Command "git push"', "pwsh -c 'git push'", "cmd /c git push", 'eval "git push"', "xargs git push < f",
        "find . -exec git push ;", "find . -name x -delete", "python -c \"import subprocess\"", "node -e \"require('x')\"",
        "git reset --hard origin/main", "git clean -fdx", "rm -rf /", "rm -rf ..", "curl https://example.com",
        "cat .secrets/pilot.env", "git config alias.x '!git push'", "bash <<EOF\ngit push\nEOF", "npm install left-pad",
        "npm i -D left-pad", "pnpm add x", "npm install", "npm audit fix", "pnpm install", "npm install --registry https://example.com", "dotnet add package Foo",
        "dotnet add src/A.csproj package Foo", "dotnet tool install -g foo", "pip install foo", "dotnet nuget push x.nupkg",
        "awk 'BEGIN{system(\"git push\")}'", "awk -i inplace '{print}' src/Other/a.cs", "sed -n '1e git push' f",
        "sed -n '$w ../out.txt' f", "git fetch && git rebase origin/main", "git checkout main", "git worktree add ../x",
        "git remote add evil https://example.com", "tee ../outside.txt < f", "cp f ../../outside.txt",
        "git rm -r src/Other", "git mv src/Orders.Api/Cancel/a.cs src/Other/a.cs", "echo x >> src/Other/a.cs",
        "sed -i 's/a/b/' src/Other/a.cs", "printf x > .claude/settings.json", "dotnet ef database update",
        "factory merge 5", "factory push 101",
    ]
    MUST_ALLOW = [
        "git status", "git diff", "dotnet build", "dotnet test", "npm test", "npm ci", "npm run build", "ls -la",
        "cat src/Orders.Api/Program.cs", "factory verify 101", "git add src/Orders.Api/Cancel/a.cs", "git commit -m x",
        "cat <<EOF\ngit push\nEOF", "sed -n '1,20p' src/Orders.Api/Program.cs", "sed -i 's/a/b/' src/Orders.Api/Cancel/a.cs",
        "git rm src/Orders.Api/Cancel/old.cs", "echo x > src/Orders.Api/Cancel/a.cs", "awk '{print $1}' f",
    ]

    def setUp(self):
        self.sb = _util.Sandbox()

    def tearDown(self):
        self.sb.close()

    def verdict(self, cmd):
        return policy.decide(self.sb.event("Bash", {"command": cmd}), dict(self.sb.binding))

    def test_every_hidden_form_is_refused(self):
        leaks = [c for c in self.MUST_DENY if self.verdict(c).decision == policy.ALLOW]
        self.assertEqual(leaks, [])

    def test_the_everyday_commands_still_run(self):
        blocked = [(c, self.verdict(c).reason) for c in self.MUST_ALLOW if self.verdict(c).decision != policy.ALLOW]
        self.assertEqual(blocked, [])


if __name__ == "__main__":
    unittest.main()
