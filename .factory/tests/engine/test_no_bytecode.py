"""The factory leaves no __pycache__ in the product: its command never writes one, and .factory/.gitignore ignores any other."""
import os
import shutil
import subprocess
import unittest

import _util

KIT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def caches(root):
    return [os.path.relpath(d, root) for d, subs, _ in os.walk(root) for s in subs if s == "__pycache__"]


class NoBytecode(unittest.TestCase):
    def test_the_factory_command_writes_no_bytecode(self):
        d = _util.tempdir(self, "factory-pyc-")
        ignore = shutil.ignore_patterns("__pycache__")
        for part in ("factory", "bin"):
            shutil.copytree(os.path.join(KIT, "tools", part), os.path.join(d, "tools", part), ignore=ignore)
        env = {k: v for k, v in os.environ.items() if k not in ("PYTHONDONTWRITEBYTECODE", "PYTHONPATH")}
        cmd = ["cmd", "/c", os.path.join(d, "tools", "bin", "factory.cmd")] if os.name == "nt" else \
            ["sh", os.path.join(d, "tools", "bin", "factory")]
        r = subprocess.run(cmd + ["--help"], cwd=d, env=env, capture_output=True, text=True, timeout=120)
        self.assertEqual(r.returncode, 0, r.stderr[-400:])
        self.assertEqual(caches(d), [])

    def test_the_kit_ignores_any_bytecode_left_in_it(self):
        d = _util.tempdir(self, "factory-pyc-git-")
        subprocess.run(["git", "init", "-q"], cwd=d, check=True)
        os.makedirs(os.path.join(d, ".factory"))
        shutil.copyfile(os.path.join(KIT, ".gitignore"), os.path.join(d, ".factory", ".gitignore"))
        for rel in (".factory/tools/factory/__pycache__/doctor.cpython-315.pyc", ".factory/tests/engine/__pycache__/_util.cpython-315.pyc"):
            r = subprocess.run(["git", "check-ignore", "-q", rel], cwd=d)
            self.assertEqual(r.returncode, 0, rel)
        self.assertEqual(subprocess.run(["git", "check-ignore", "-q", ".factory/tools/bin/factory"], cwd=d).returncode, 1)


if __name__ == "__main__":
    unittest.main()
