"""Reference lint for a design document (the hld and lld skills, step «Verify»).

It proves only that the code names a document cites exist — not that what the document says about them is true; that is
the claim review's job. It reads one Markdown file and reports:
  * a backticked code name the repository's code does not declare — a path, a `Project.*` namespace, a PascalCase or
    camelCase name, a dotted member (`Errors.Attachments.NotFound`), an UPPER_SNAKE table or column, a `VERB /api/...`
    route (matched against the controllers' assembled routes and verbs);
  * a relative Markdown link whose target does not exist;
  * a `path:line` or `path:from-to` citation whose file is missing or whose lines are out of range;
  * Arabic-Indic digits (the documents use Western digits);
  * the open markers (`[NEEDS CLARIFICATION`, `TBD`) and the `UNVERIFIED —` lines, as counts; with --final an open
    marker is a problem too.

A name the document introduces or cites from elsewhere is written with its marker right after the closing backtick:
`Name` (new) — not in the code yet, whatever its approval (`(proposed)` is read the same); `Name` (external) — another
product's; `Name` (historical) — no longer in the code. Only that span is skipped, and it is not validated.

What it does not catch (Codex's verify, 2026-12-06): a bare file name with no folder; a path with spaces; a route a
minimal-API map declares rather than a controller attribute; a dotted or generic name whose parts each exist somewhere
but not together; a tail path that matches the right name in the wrong folder. The claim review covers these.

What it never reads: configuration and credential files (`appsettings*.json`, `*.lic`, `.env*`, the Postman settings,
`*.pfx`, `*.key`). They are excluded from every search and every citation read; citing one is reported, not opened.
Names are searched in code, the generated data dictionary and the Oracle scripts — never in other Markdown, so a
document cannot prove itself.

Usage:  python -I check_refs.py <document.md> [--repo <repository root>] [--final]
Exit: 0 clean · 1 a problem · 2 a usage error or a lookup that could not run (reported as UNVERIFIED, never as absent).
It runs `git ls-files` and `git grep` only; it writes nothing and opens no network connection.
"""
import argparse
import re
import subprocess
import sys
from pathlib import Path

SECRET_PATTERNS = ("appsettings", ".lic", ".env", "postman.settings.json", ".pfx", ".key", ".pem", ".cer", ".crt",
                   ".p12", ".jks", ".snk")
EXCLUDES = [":(exclude,glob)**/appsettings*.json", ":(exclude,glob)**/.env*", ":(exclude,glob)**/postman.settings.json"] + \
           [f":(exclude,glob)**/*{ext}" for ext in (".lic", ".pfx", ".key", ".pem", ".cer", ".crt", ".p12", ".jks", ".snk")]
# Names are looked up in the code (no Markdown, so a document cannot prove itself), then in the generated dictionary.
NAME_SCOPES = (["backend", "frontend", "tests", "tools", "deploy/oracle", "Project.slnx", ":(exclude,glob)**/*.md"],
               ["docs/DATA-DICTIONARY.md"])

SPAN = re.compile(r"`([^`\n]{2,200})`(\s*\((new|proposed|external|historical)\))?")
LINK = re.compile(r"\]\((?!https?:|mailto:|#)([^)\s]+)\)")
ANCHOR = re.compile(r"#L(\d+)(?:-L?(\d+))?$")
CITATION = re.compile(r"^(?P<path>[\w./\\-]+\.\w+):(?P<from>\d+)(?:-(?P<to>\d+))?$")
PATH_LIKE = re.compile(r"^[\w.-]+(?:[/\\][\w.\-*{}<>]+)+/?$")
NAMESPACE = re.compile(r"^Project(?:\.[A-Z]\w*)+$")
DOTTED = re.compile(r"^[A-Z]\w*(?:\.[A-Z]\w*)+(?:\(\))?$")
PASCAL = re.compile(r"^[A-Z][a-z0-9]+(?:[A-Z][a-z0-9]*)+(?:<[\w, ]+>)?(?:\(\))?$")
CAMEL = re.compile(r"^[a-z]+(?:[A-Z][a-z0-9]*)+(?:\(\))?$")
UPPER_SNAKE = re.compile(r"^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+(?:\.[A-Z][A-Z0-9_]*)?$")
ROUTE = re.compile(r"^(?P<verb>GET|POST|PUT|PATCH|DELETE|HEAD)\s+(?P<path>/api/[\w/{}.:?=-]+)$")
BARE_ROUTE = re.compile(r"^/api/[\w/{}.:-]+$")
MEDIA_TYPE = re.compile(r"^(?:application|image|text|audio|video|multipart|font|message)/[\w.+*-]+$")
ARABIC_INDIC = re.compile(r"[٠-٩۰-۹]")
CLASS_ROUTE = re.compile(r'\[Route\("([^"]+)"\)\]')
ACTION = re.compile(r'Http(Get|Post|Put|Patch|Delete|Head)(?:\("([^"]*)"\))?')


class LookupFailed(Exception):
    pass


def git(repo: Path, *args: str) -> subprocess.CompletedProcess:
    return subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True, encoding="utf-8")


def is_secret(path: str) -> bool:
    low = path.replace("\\", "/").lower().rsplit("/", 1)[-1]
    return any(p in low for p in SECRET_PATTERNS)


def code_has_word(repo: Path, word: str) -> bool:
    for scope in NAME_SCOPES:
        r = git(repo, "grep", "-q", "-w", "-F", "-I", "--no-textconv", "--", word, *scope, *EXCLUDES)
        if r.returncode > 1:
            raise LookupFailed(r.stderr.strip().splitlines()[-1] if r.stderr.strip() else f"git grep exit {r.returncode}")
        if r.returncode == 0:
            return True
    return False


def norm_template(t: str) -> str:
    t = re.sub(r"\{(\w+)(:[^}]*)?\??\}", r"{\1}", t.strip("/").lower())
    return re.sub(r"\?.*$", "", t)


def controller_routes(repo: Path, tracked: list[str]) -> set[tuple[str, str]]:
    routes: set[tuple[str, str]] = set()
    for path in tracked:
        if not (path.startswith("backend/") and path.endswith("Controller.cs")) or is_secret(path):
            continue
        try:
            text = (repo / path).read_text(encoding="utf-8", errors="replace")
        except OSError as e:
            raise LookupFailed(f"cannot read {path}: {e.strerror}")
        m = CLASS_ROUTE.search(text)
        prefix = m.group(1) if m else ""
        for verb, tmpl in ACTION.findall(text):
            full = tmpl[1:] if tmpl.startswith("~/") else "/".join(p for p in (prefix, tmpl) if p)
            routes.add((verb.upper(), norm_template(full)))
    return routes


def path_exists(repo: Path, path: str, tracked: list[str], bases: list[Path]) -> bool:
    clean = path.replace("\\", "/").split("#")[0].rstrip("/")
    if not any(ch in clean for ch in "*<{") and any((b / clean).exists() for b in bases):
        return True
    # A placeholder (<Module>, {id}, *) stands for one path segment, ** for any; the path may be written from the
    # repository root or as a tail (`shared/api/endpoints.ts`), and may name a folder.
    body = ""
    for tok in re.split(r"(\*\*|\*|<[^>]*>|\{[^}]*\})", clean):
        if tok == "**":
            body += ".*"
        elif tok == "*":
            body += "[^/]*"
        elif tok.startswith("<") or tok.startswith("{"):
            body += "[^/]+"
        else:
            body += re.escape(tok)
    pattern = re.compile(r"^(?:.*/)?" + body + r"(?:/.*)?$")
    return any(pattern.match(t) for t in tracked)


def resolve_citation(repo: Path, target: str, tracked: list[str], bases: list[Path]) -> Path | None:
    target = target.replace("\\", "/")
    if target in tracked:
        return repo / target
    for b in bases:
        if (b / target).is_file():
            return b / target
    hits = [t for t in tracked if t.endswith("/" + target)]
    return repo / hits[0] if len(hits) == 1 else None


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("document")
    ap.add_argument("--repo", default=".")
    ap.add_argument("--final", action="store_true", help="an open marker is a problem")
    args = ap.parse_args()

    doc, repo = Path(args.document).resolve(), Path(args.repo).resolve()
    if not doc.is_file():
        print(f"no such document: {doc}")
        return 2
    listing = git(repo, "ls-files")
    if listing.returncode != 0:
        print(f"UNVERIFIED — reference lint — git could not list {repo}: {listing.stderr.strip()[:200]}")
        return 2
    tracked = listing.stdout.splitlines()
    bases = [doc.parent, doc.parent.parent]
    route_index: list[set[tuple[str, str]]] = []

    def routes() -> set[tuple[str, str]]:
        # Built on the first route the document cites, never for a document that cites none.
        if not route_index:
            route_index.append(controller_routes(repo, tracked))
        return route_index[0]

    def line_count(found: Path) -> int:
        try:
            return len(found.read_text(encoding="utf-8", errors="replace").splitlines())
        except OSError as e:
            raise LookupFailed(f"cannot read {found.name}: {e.strerror}")

    problems: list[str] = []
    failed: list[str] = []
    checked = 0
    seen: set[str] = set()
    text = doc.read_text(encoding="utf-8")

    def report(n: int, msg: str) -> None:
        problems.append(f"line {n}: {msg}")

    for n, line in enumerate(text.splitlines(), start=1):
        if ARABIC_INDIC.search(line):
            report(n, "Arabic-Indic digit — write Western digits")
        for target in LINK.findall(line):
            checked += 1
            if is_secret(target.split("#")[0]):
                report(n, f"links a configuration or credential file, which is never opened: {target}")
            elif not path_exists(repo, target, tracked, bases):
                report(n, f"link target not found: {target}")
            elif (anchor := ANCHOR.search(target)):
                found = resolve_citation(repo, target.split("#")[0], tracked, bases)
                lo, hi = int(anchor.group(1)), int(anchor.group(2) or anchor.group(1))
                try:
                    length = line_count(found) if found else 0
                except LookupFailed as e:
                    failed.append(f"line {n}: {target} — {e}")
                    continue
                if found and (lo < 1 or hi < lo or hi > length):
                    report(n, f"{target}: line anchor out of range ({found.name} has {length})")
        for m in SPAN.finditer(line):
            span, marker = m.group(1).strip(), m.group(3)
            if marker or span in seen or MEDIA_TYPE.match(span):
                continue
            seen.add(span)
            try:
                cit, rt = CITATION.match(span), ROUTE.match(span)
                if cit:
                    checked += 1
                    target = cit.group("path")
                    if is_secret(target):
                        report(n, f"cites a configuration or credential file, which is never opened: {span}")
                        continue
                    found = resolve_citation(repo, target, tracked, bases)
                    if not found:
                        report(n, f"cited file not found (or ambiguous): {span}")
                        continue
                    length = line_count(found)
                    lo, hi = int(cit.group("from")), int(cit.group("to") or cit.group("from"))
                    if lo < 1 or hi < lo or hi > length:
                        report(n, f"{span}: lines out of range ({found.name} has {length})")
                elif rt or BARE_ROUTE.match(span):
                    checked += 1
                    verb = rt.group("verb") if rt else None
                    path = norm_template((rt.group("path") if rt else span)[1:])
                    ok = any(p == path and (verb is None or v == verb) for v, p in routes())
                    if not ok:
                        report(n, f"no controller action serves {span}")
                elif PATH_LIKE.match(span) and not span.startswith("http"):
                    checked += 1
                    if not path_exists(repo, span, tracked, bases):
                        report(n, f"path not in the repository: {span}")
                elif NAMESPACE.match(span) or DOTTED.match(span):
                    checked += 1
                    parts = span.rstrip("()").split(".")
                    if NAMESPACE.match(span):
                        ok = code_has_word(repo, span)
                    else:
                        ok = all(code_has_word(repo, p) for p in parts)
                    if not ok:
                        report(n, f"not declared in the code: {span}")
                elif PASCAL.match(span) or CAMEL.match(span) or UPPER_SNAKE.match(span):
                    checked += 1
                    words = re.findall(r"[A-Za-z_][\w]*", span.rstrip("()"))
                    if not all(code_has_word(repo, w) for w in words):
                        report(n, f"not declared in the code: {span}")
            except LookupFailed as e:
                failed.append(f"line {n}: {span} — {e}")

    open_markers = len(re.findall(r"\[NEEDS CLARIFICATION|\bTBD\b", text))
    unverified = len(re.findall(r"\bUNVERIFIED\b", text))
    if args.final and open_markers:
        problems.append(f"{open_markers} open marker(s) left in a final document")
    print(f"checked {checked} references in {doc.name}; {len(problems)} problem(s); {len(failed)} lookup(s) failed; "
          f"{open_markers} open marker(s); {unverified} UNVERIFIED line(s)")
    for item in problems:
        print("  " + item)
    for item in failed:
        print("  UNVERIFIED — lookup failed — " + item)
    if failed:
        return 2
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
