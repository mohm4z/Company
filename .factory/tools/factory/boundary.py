"""The identifier check before text leaves the PC for a class B worker (CLAUDE.md «The pipeline — plan, argue,
code, verify, hunt, gate», the boundary), and the strip that makes an excerpt pass it.

IDS = the distinct type names (`class|interface|enum|record|struct|type Name`, 4 or more characters, starting upper-case) in
the project's source, plus every table of a `CREATE TABLE` in its scripts; sorted, the first 300. MATCHES = the IDS entries
that occur in the text as whole tokens, plus the date stamps and board ids that tie a text to the project's history. Digits
are folded to Western first, so an Arabic-Indic date is a date. The text passes only with MATCHES = 0.
The strip deletes whole lines that name one, never renames anything, and keeps at most 50 lines.
"""
import os
import re

TYPE_DECL = re.compile(r"\b(?:class|interface|enum|record|struct|type)\s+([A-Z][A-Za-z0-9_]{3,})\b")
CREATE_TABLE = re.compile(r"\bCREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:[\"\[`]?\w+[\"\]`]?\.)?[\"\[`]?(\w+)[\"\]`]?", re.I)
SOURCE_EXT = (".cs", ".ts", ".tsx", ".sql")
SKIP_DIRS = {".git", "node_modules", "bin", "obj", ".verify", "dist", "build"}
LIMIT = 300
MAX_LINES = 50
STAMPS = [re.compile(r"\b(?:19|20)\d{2}[-/.](?:0?[1-9]|1[0-2])[-/.](?:0?[1-9]|[12]\d|3[01])\b"),   # 2026-12-11
          re.compile(r"\b(?:0?[1-9]|[12]\d|3[01])[-/.](?:0?[1-9]|1[0-2])[-/.](?:19|20)\d{2}\b"),   # 11/12/2026
          re.compile(r"miro\.com/app/board/\S+", re.I),
          re.compile(r"\buXjV[A-Za-z0-9_\-]{4,}=?")]                                              # a Miro board id
DIGITS = {**{0x0660 + i: str(i) for i in range(10)}, **{0x06F0 + i: str(i) for i in range(10)}}


def fold_digits(text):
    return text.translate(DIGITS)


def identifiers(worktree, limit=LIMIT):
    found = set()
    for root, dirs, files in os.walk(worktree):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for name in files:
            if not name.endswith(SOURCE_EXT):
                continue
            try:
                with open(os.path.join(root, name), encoding="utf-8", errors="replace") as f:
                    text = f.read()
            except OSError:
                continue
            if name.endswith(".sql"):
                found.update(CREATE_TABLE.findall(text))
            else:
                found.update(TYPE_DECL.findall(text))
            if ".sql" not in name and "CREATE TABLE" in text.upper():
                found.update(CREATE_TABLE.findall(text))
    return sorted(found)[:limit]


def _token(ident):
    return re.compile(r"(?<![A-Za-z0-9_])%s(?![A-Za-z0-9_])" % re.escape(ident))


def hits(text, ids):
    """Every match in the text: (kind, what) — kind is id or stamp."""
    text = fold_digits(text)
    out = [("id", i) for i in ids if i and _token(i).search(text)]
    for rx in STAMPS:
        out += [("stamp", m.group(0)) for m in rx.finditer(text)]
    return out


def check(text, ids):
    h = hits(text, ids)
    return {"ids": len(ids), "matches": len(h), "kinds": sorted({k for k, _ in h})}


def strip(text, ids, max_lines=MAX_LINES):
    """Whole lines naming an identifier, a date stamp or a board id are deleted; at most max_lines are kept."""
    kept, removed = [], 0
    for line in text.splitlines():
        if hits(line, ids):
            removed += 1
            continue
        kept.append(line)
    cut = max(0, len(kept) - max_lines)
    return "\n".join(kept[:max_lines]) + ("\n" if kept else ""), removed, cut
