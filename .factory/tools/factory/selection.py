"""test-select and scope-check: which tests a change needs, and whether a change stays inside its item's paths.

The project's factory.json maps folders to projects, names each project's tests and the projects it depends on, the guard tests
with their applicability, the impact rules (configuration-selected implementations, generated clients, shared fixtures) and the
files whose impact is uncertain, which select the full suite.
"""
import glob
import json
import os
import re

from . import paths as P

DOC_ONLY = ["**/*.md", "docs/**", "specs/**", ".verify/**"]
DOUBT = ["**/Directory.Build.*", "Directory.Build.*", "**/Directory.Packages.props", "Directory.Packages.props", "**/*.targets",
         "*.targets"]                     # an MSBuild import reaches every project under it: the impact is not known
PROJECT_REF = re.compile(r"<ProjectReference\s+Include\s*=\s*\"([^\"]+)\"", re.I)
TEST_PROJECT = re.compile(r"Microsoft\.NET\.Test\.Sdk|<IsTestProject>\s*true\s*</IsTestProject>", re.I)
CLIENT_SOURCE = (".ts", ".tsx", ".js", ".jsx", ".mts", ".cts")
IMPORT = re.compile(r"""(?:import|export)\s[^'"]*?from\s*['"]([^'"]+)['"]|import\s*\(\s*['"]([^'"]+)['"]\s*\)|"""
                    r"""require\(\s*['"]([^'"]+)['"]\s*\)|import\s+['"]([^'"]+)['"]""")
REVERSE_DEPTH = 3


KNOWN = {"verify", "projects", "client", "guards", "impact", "uncertain", "data", "reviewer", "generated", "no_tests", "release",
         "settings", "branches", "review", "team"}
FORBIDDEN_KEYS = {"__proto__", "constructor", "prototype"}


class ConfigError(ValueError):
    pass


def _forbidden(obj, where="factory.json"):
    if isinstance(obj, dict):
        for k, v in obj.items():
            if k in FORBIDDEN_KEYS:
                raise ConfigError("%s has the key %r: refused, never ignored" % (where, k))
            _forbidden(v, "%s.%s" % (where, k))
    elif isinstance(obj, list):
        for i, v in enumerate(obj):
            _forbidden(v, "%s[%d]" % (where, i))


def load_config(worktree):
    """factory.json, fail-closed: an unknown top-level key or a prototype key anywhere is refused, never ignored
    (a misspelt key would otherwise switch a check off in silence). A key starting with "_" is a comment."""
    with open(os.path.join(worktree, "factory.json"), encoding="utf-8") as f:
        config = json.load(f)
    if not isinstance(config, dict):
        raise ConfigError("factory.json is not one JSON object")
    unknown = sorted(k for k in config if k not in KNOWN and not k.startswith("_"))
    if unknown:
        raise ConfigError("factory.json has unknown keys %s (known: %s)" % (", ".join(unknown), ", ".join(sorted(KNOWN))))
    _forbidden(config)
    return config


def _owner(path, projects):
    best, best_len = None, -1
    for name, p in projects.items():
        root = p["path"].rstrip("/") + "/"
        if path.lower().startswith(root.lower()) and len(root) > best_len:
            best, best_len = name, len(root)
    return best


def _test_owner(path, projects):
    for name, p in projects.items():
        for t in p.get("tests", []):
            if path.lower().startswith(t.rstrip("/").lower() + "/"):
                return t
    return None


def _norm(path):
    return os.path.normpath(path).replace("\\", "/").lower()


def project_graph(worktree, projects):
    """depends_on read from the projects' own csproj files (ProjectReference), joined to what factory.json says."""
    by_dir = {}
    for name, p in projects.items():
        by_dir[_norm(p["path"].rstrip("/"))] = name
    out = {name: set(p.get("depends_on", [])) for name, p in projects.items()}
    for name, p in projects.items():
        for csproj in glob.glob(os.path.join(worktree, p["path"], "*.csproj")):
            try:
                with open(csproj, encoding="utf-8", errors="replace") as f:
                    text = f.read()
            except OSError:
                continue
            for ref in PROJECT_REF.findall(text):
                target = os.path.relpath(os.path.normpath(os.path.join(os.path.dirname(csproj), ref.replace("\\", "/"))),
                                         worktree)
                dep = by_dir.get(_norm(os.path.dirname(target)))
                if dep and dep != name:
                    out[name].add(dep)
    return {name: dict(p, depends_on=sorted(out[name])) for name, p in projects.items()}


def _resolve_import(spec, importer, root_abs):
    if not spec.startswith("."):
        return None
    base = os.path.normpath(os.path.join(os.path.dirname(importer), spec))
    for cand in [base] + [base + e for e in CLIENT_SOURCE] + [os.path.join(base, "index" + e) for e in CLIENT_SOURCE]:
        if os.path.isfile(cand):
            return os.path.normcase(cand)
    return None


def client_importers(worktree, client, changed_file):
    """The feature folders whose files import changed_file, followed back REVERSE_DEPTH steps. None — the whole client — when
    no feature imports it, when a file outside the features that nothing imports (the shell, a test) reaches it, or when the
    chain is longer than REVERSE_DEPTH."""
    root_abs = os.path.join(worktree, client["root"])
    files = [os.path.join(d, f) for d, _, fs in os.walk(root_abs) if "node_modules" not in d for f in fs
             if f.endswith(CLIENT_SOURCE)]
    imports = {}
    for f in files:
        try:
            with open(f, encoding="utf-8", errors="replace") as h:
                text = h.read()
        except OSError:
            continue
        for m in IMPORT.finditer(text):
            target = _resolve_import(next(g for g in m.groups() if g), f, root_abs)
            if target:
                imports.setdefault(target, set()).add(os.path.normcase(f))
    feats_abs = os.path.normcase(os.path.normpath(os.path.join(worktree, client["features"])))
    frontier, seen, features = {os.path.normcase(os.path.normpath(os.path.join(worktree, changed_file)))}, set(), set()
    for _ in range(REVERSE_DEPTH):
        nxt = set()
        for f in frontier:
            for imp in imports.get(f, ()):
                if imp in seen:
                    continue
                seen.add(imp)
                if imp.startswith(feats_abs + os.sep):
                    features.add(imp[len(feats_abs) + 1:].split(os.sep, 1)[0])
                elif not imports.get(imp):
                    return None
                else:
                    nxt.add(imp)
        frontier = nxt
        if not frontier:
            return sorted(features) or None
    return None


def inventory(worktree, config):
    """Every test project of the solution is known to factory.json, and every test folder factory.json names is in the
    solution. Returns the problems."""
    sols = glob.glob(os.path.join(worktree, "*.slnx")) + glob.glob(os.path.join(worktree, "*.sln"))
    if not sols:
        return []
    in_solution = set()
    for sol in sols:
        with open(sol, encoding="utf-8", errors="replace") as f:
            text = f.read()
        for rel in re.findall(r"""["']([^"']+\.csproj)["']""", text):
            path = os.path.join(worktree, rel.replace("\\", "/"))
            try:
                with open(path, encoding="utf-8", errors="replace") as f:
                    if TEST_PROJECT.search(f.read()):
                        in_solution.add(_norm(os.path.dirname(rel.replace("\\", "/"))))
            except OSError:
                pass
    known = {_norm(t.rstrip("/")) for p in config.get("projects", {}).values() for t in p.get("tests", [])}
    if (config.get("guards") or {}).get("tests"):
        known.add(_norm(config["guards"]["tests"].rstrip("/")))
    problems = ["test project %s is in the solution but not in factory.json: no change would select it" % d
                for d in sorted(in_solution - known)]
    problems += ["factory.json names the tests %s, which are not a test project of the solution" % d
                 for d in sorted(known - in_solution)]
    return problems


def _dependents(changed_projects, projects):
    out = set(changed_projects)
    grew = True
    while grew:
        grew = False
        for name, p in projects.items():
            if name not in out and set(p.get("depends_on", [])) & out:
                out.add(name)
                grew = True
    return out


def select(changed, config, deleted=(), worktree=None, full=False):
    """deleted: the paths the change deletes or renames away; any that is not a document selects the full suite.
    full: CHECK — the whole suite, whatever changed."""
    projects = config.get("projects", {})
    if worktree:
        projects = project_graph(worktree, projects)
    client = config.get("client") or {}
    guards = config.get("guards") or {}
    sel = {"tests": set(), "client": set(), "guards": False, "full": False, "reasons": []}
    touched = set()
    if full:
        sel["full"] = True
        sel["reasons"].append("the full suite was asked for (CHECK)")
    for f in deleted:
        f = f.replace("\\", "/")
        if not P.matches(f, DOC_ONLY + config.get("no_tests", [])):
            sel["full"] = True
            sel["reasons"].append("%s: deleted or renamed, full suite" % f)
    for f in changed:
        f = f.replace("\\", "/")
        if P.matches(f, config.get("uncertain", []) + DOUBT):
            sel["full"] = True
            sel["reasons"].append("%s: impact uncertain, full suite" % f)
            continue
        if P.matches(f, guards.get("applies_when", [])):
            sel["guards"] = True
        mapped = False
        for rule in config.get("impact", []):
            if P.matches(f, rule["when"]):
                mapped = True
                touched.update(rule.get("also", []))
                if rule.get("client"):
                    sel["client"].add("*")
                sel["reasons"].append("%s: impact rule adds %s%s" % (f, ", ".join(rule.get("also", [])), " and the client" if rule.get("client") else ""))
        t = _test_owner(f, projects)
        if t:
            sel["tests"].add(t)
            continue
        if client.get("root") and f.lower().startswith(client["root"].lower()):
            feats = client.get("features", "")
            if feats and f.lower().startswith(feats.lower()):
                sel["client"].add(f[len(feats):].split("/", 1)[0])
            elif worktree and feats and f.endswith(CLIENT_SOURCE) and os.path.isfile(os.path.join(worktree, f)):
                users = client_importers(worktree, client, f)
                if users is None:
                    sel["client"].add("*")
                    sel["reasons"].append("%s: imported outside the features, the whole client" % f)
                else:
                    sel["client"].update(users)
                    sel["reasons"].append("%s: imported by %s" % (f, ", ".join(users) or "no feature"))
            else:
                sel["client"].add("*")
            continue
        o = _owner(f, projects)
        if o:
            touched.add(o)
        elif not mapped and not P.matches(f, DOC_ONLY + config.get("no_tests", [])):
            sel["full"] = True
            sel["reasons"].append("%s: in no project, full suite" % f)
    for name in sorted(_dependents(touched, projects)):
        sel["tests"].update(projects[name].get("tests", []))
    if sel["full"]:
        sel["tests"] = {t for p in projects.values() for t in p.get("tests", [])}
        sel["client"] = {"*"} if client else set()
        sel["guards"] = True
    if "*" in sel["client"]:
        sel["client"] = {"*"}
    out = {"tests": sorted(sel["tests"]), "client": sorted(sel["client"]), "guards": sel["guards"], "full": sel["full"],
           "reasons": sel["reasons"]}
    if out["guards"] and guards.get("tests"):
        out["tests"] = sorted(set(out["tests"]) | {guards["tests"]})
    return out


def scope(changed, allowed, protected):
    """(outside, protected_touched): the files outside the item's paths, and the protected ones touched."""
    outside = [f for f in changed if not P.matches(f, allowed) and not P.matches(f, [".verify/**"])]
    prot = [f for f in changed if P.matches(f, protected)]
    return outside, prot
