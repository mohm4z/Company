import json
import os
import shutil
import sys
import tempfile
import time

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))   # the kit: <product>/.factory
PROJECT = os.path.dirname(ROOT)   # the product's root, holding CLAUDE.md and .claude/
LIB = os.path.join(ROOT, "tools")
RUN = os.path.join(ROOT, "tools", "hooks", "run.py")
FIXTURES = os.path.join(ROOT, "tests", "engine", "fixtures")
if LIB not in sys.path:
    sys.path.insert(0, LIB)


def _force(func, path, *_):
    os.chmod(path, 0o666)                                # git's object files are read-only on Windows
    func(path)


def tempdir(case, prefix="factory-"):
    """A temporary folder removed after the test, so repeated runs leave nothing behind."""
    d = tempfile.mkdtemp(prefix=prefix)
    kw = {"onexc": _force} if sys.version_info >= (3, 12) else {"onerror": _force}
    case.addCleanup(_remove, d, kw)
    return d


def _remove(d, kw, tries=6):
    """Item 29a: on a loaded Windows PC a child process (git, PowerShell) may still hold a file for a moment after it
    exits, and rmtree then fails with «directory is not empty». A cleanup is retried with a short wait, and a folder that
    still will not go is left in the temp folder: removing it is housekeeping, never what a test proves."""
    for i in range(tries):
        if not os.path.exists(d):
            return
        try:
            shutil.rmtree(d, **kw)
            return
        except OSError:
            time.sleep(0.1 * (2 ** i))
    shutil.rmtree(d, ignore_errors=True)


def words_clone(case, words=None, commit=True, project_words=None, kit_code=False):
    """A made-up clone of a made-up origin, with the blocked-words list in .factory/tools/guards: <words> (fake words only),
    committed or left as a local copy git does not track; with <project_words>, the project's list is on origin's main, which
    the clone has fetched but not pulled. kit_code copies the kit's Python beside it (factory and the prompt guard).
    Returns (the clone's .factory folder, the list's path)."""
    import subprocess
    top = tempdir(case, "factory-words-")

    def git(cwd, *a):
        subprocess.run(["git", "-c", "user.email=t@t", "-c", "user.name=t", *a], cwd=cwd, check=True, capture_output=True)
    origin, clone = os.path.join(top, "origin"), os.path.join(top, "clone")
    git(top, "init", "-q", "-b", "main", origin)
    with open(os.path.join(origin, "README"), "w") as f:
        f.write("x\n")
    git(origin, "add", "README")
    git(origin, "commit", "-qm", "x")
    git(top, "clone", "-q", origin, clone)
    kit = os.path.join(clone, ".factory")
    guards = os.path.join(kit, "tools", "guards")
    os.makedirs(guards)
    if kit_code:
        os.makedirs(os.path.join(kit, "tools", "hooks"))
        shutil.copytree(os.path.join(ROOT, "tools", "factory"), os.path.join(kit, "tools", "factory"),
                        ignore=shutil.ignore_patterns("__pycache__"))
        shutil.copy(os.path.join(ROOT, "tools", "hooks", "prompt_guard.py"), os.path.join(kit, "tools", "hooks"))
    rel = ".factory/tools/guards/blocked-words.txt"
    if project_words is not None:
        os.makedirs(os.path.join(origin, ".factory", "tools", "guards"))
        with open(os.path.join(origin, *rel.split("/")), "w", encoding="utf-8") as f:
            f.write(project_words)
        git(origin, "add", rel)
        git(origin, "commit", "-qm", "the project's list")
        git(clone, "fetch", "-q", "origin")
    listed = os.path.join(guards, "blocked-words.txt")
    if words is not None:
        with open(listed, "w", encoding="utf-8") as f:
            f.write(words)
        if commit:
            git(clone, "add", rel)
            git(clone, "commit", "-qm", "the project's list")
    return kit, listed


class Sandbox:
    """A temporary worktree, a state folder outside it, a fake Boards file and a binding."""

    def __init__(self, profile="coder", cls="W", paths=None, item=101, generation=1, pc="dev1", **extra):
        self.dir = tempfile.mkdtemp(prefix="factory-test-")
        self.worktree = os.path.join(self.dir, "wt")
        os.makedirs(self.worktree)
        self.state = os.path.join(self.dir, "state")
        self.boards_path = os.path.join(self.dir, "boards.json")
        with open(self.boards_path, "w", encoding="utf-8") as f:
            json.dump({"next": 1000, "items": {str(item): {"id": item, "rev": 3, "fields": {
                "System.State": "Active", "Custom.FactoryClaimPC": pc, "Custom.FactoryClaimGeneration": generation}}}}, f)
        self.binding = dict(item=item, generation=generation, pc=pc, profile=profile, feature="F1",
                            worktree=self.worktree, paths=paths if paths is not None else ["src/Orders.Api/Cancel/**", "tests/Orders.Api.Tests/Cancel/**"],
                            state_dir=self.state, boards="fake:" + self.boards_path, run_id="r1", branch="feature/101-cancel",
                            identifiers=["contoso-orders", "OrdersDb"], stage_models={"pr-reviewer": ["sonnet"], "spec-writer": ["sonnet", "opus"],
                                                                                  "qa-verifier": ["sonnet"], "Explore": ["haiku", "inherit"]})
        self.binding["class"] = cls
        self.binding.update(extra)
        self.binding_path = os.path.join(self.dir, "binding.json")
        self.write_binding()

    def write_binding(self):
        with open(self.binding_path, "w", encoding="utf-8") as f:
            json.dump(self.binding, f)

    def path(self, rel):
        return os.path.join(self.worktree, rel)

    def event(self, tool, tool_input, agent_type=None, **kw):
        e = {"hook_event_name": "PreToolUse", "tool_name": tool, "tool_input": tool_input, "cwd": self.worktree}
        if agent_type:
            e["agent_type"] = agent_type
        e.update(kw)
        return e

    def env(self, **kw):
        env = dict(os.environ, FACTORY_BINDING=self.binding_path)
        env.pop("FACTORY_FAKE_UNREADABLE", None)
        env.update(kw)
        return env

    def close(self):
        shutil.rmtree(self.dir, ignore_errors=True)


def run_hook(event_name, payload, env):
    import subprocess
    r = subprocess.run([sys.executable, RUN, event_name], input=json.dumps(payload).encode(), env=env, capture_output=True, timeout=60)
    out = r.stdout.decode("utf-8", errors="replace").strip()
    return r.returncode, (json.loads(out) if out else None), r.stderr.decode("utf-8", errors="replace")
