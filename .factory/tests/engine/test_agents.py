"""The agent files: each declares its own lean tool list and a model, and names no skill file that is not there."""
import os
import re
import unittest

import _util

AGENTS = os.path.join(_util.PROJECT, ".claude", "agents")


def front(path):
    with open(path, encoding="utf-8") as f:
        text = f.read()
    m = re.match(r"^---\n(.*?)\n---\n", text.replace("\r\n", "\n"), re.S)
    fields = dict(re.findall(r"^(\w+):\s*(.*)$", m.group(1), re.M)) if m else {}
    return fields, text


class AgentFiles(unittest.TestCase):
    def setUp(self):
        self.files = sorted(os.path.join(AGENTS, f) for f in os.listdir(AGENTS)
                            if f.endswith(".md"))
        self.assertTrue(self.files)

    def test_every_agent_lists_its_tools_and_no_wildcard(self):
        # A lean tool list cut an agent's start context by 47 % (rules-details/how-work-is-done.md «Keep the cost down»).
        for path in self.files:
            with self.subTest(agent=os.path.basename(path)):
                fields, _ = front(path)
                tools = [t.strip() for t in fields.get("tools", "").split(",") if t.strip()]
                self.assertTrue(tools, "no tools list")
                self.assertNotIn("*", tools)
                self.assertLessEqual(len(tools), 10)

    def test_every_skill_path_an_agent_names_exists(self):
        for path in self.files:
            _, text = front(path)
            for rel in re.findall(r"`(\.claude/skills/[^`]+?\.md)`", text):
                with self.subTest(agent=os.path.basename(path), skill=rel):
                    self.assertTrue(os.path.isfile(os.path.join(_util.PROJECT, *rel.split("/"))))

    def test_the_coder_runs_on_opus(self):
        fields, _ = front(os.path.join(AGENTS, "coder.md"))
        self.assertEqual(fields.get("model"), "opus")


if __name__ == "__main__":
    unittest.main()
