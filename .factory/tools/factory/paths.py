"""Path normalisation and glob matching shared by the guard, scope-check and test-select. Case-insensitive, as on Windows."""
import os
import re
from functools import lru_cache


def norm(path, base=None):
    """An absolute, forward-slashed, lower-cased path; a relative one is resolved against base."""
    p = str(path).strip().strip('"').strip("'")
    if base and not _is_abs(p):
        p = os.path.join(base, p)
    p = os.path.normpath(p).replace("\\", "/")
    if len(p) >= 2 and p[1] == ":":
        p = p[0].lower() + p[1:]
    if p.startswith("/") and len(p) > 2 and p[2] == "/" and p[1].isalpha():
        p = p[1].lower() + ":" + p[2:]          # /f/x (Git Bash) is f:/x
    return p.lower()


def _is_abs(p):
    return os.path.isabs(p) or (len(p) > 1 and p[1] == ":") or p.startswith("/")


def relative(path, root):
    """path relative to root (both normalised), or None when it is outside root."""
    p, r = norm(path, root), norm(root)
    if p == r:
        return ""
    if p.startswith(r.rstrip("/") + "/"):
        return p[len(r.rstrip("/")) + 1:]
    return None


@lru_cache(maxsize=512)
def _rx(pattern):
    pat = pattern.replace("\\", "/").lower()
    out, i = [], 0
    while i < len(pat):
        if pat.startswith("**/", i):
            out.append("(?:.*/)?"); i += 3
        elif pat.startswith("**", i):
            out.append(".*"); i += 2
        elif pat[i] == "*":
            out.append("[^/]*"); i += 1
        elif pat[i] == "?":
            out.append("[^/]"); i += 1
        else:
            out.append(re.escape(pat[i])); i += 1
    return re.compile("^" + "".join(out) + "$")


def matches(rel_path, patterns):
    """Whether a path relative to the worktree matches any of the globs (a folder pattern ending in / covers its tree)."""
    rp = rel_path.replace("\\", "/").lower()
    for pat in patterns or ():
        pat = pat.strip()
        if not pat:
            continue
        if pat.endswith("/"):
            pat += "**"
        if _rx(pat).match(rp):
            return True
    return False
