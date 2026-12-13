"""The prompt scan: a pasted secret, token or personal record never leaves the PC; each @-mention is resolved and scanned.

Standard library only. Every refusal names the kind of thing found and, for a mention, its path, never the content.
Project identifiers are not checked here (a local prompt may name the project); research calls are checked by PreToolUse.
"""
import os
import re

MAX_MENTION_BYTES = 256 * 1024

PATTERNS = [
    ("a private key", re.compile(r"-----BEGIN (?:RSA |EC |OPENSSH |DSA |ENCRYPTED )?PRIVATE KEY-----")),
    ("an Azure DevOps token", re.compile(r"(?<![a-z0-9])[a-z2-7]{52}(?![a-z0-9])")),
    ("an Azure DevOps token", re.compile(r"(?<![A-Za-z0-9])[A-Za-z0-9]{76}AZDO[A-Za-z0-9]{4}(?![A-Za-z0-9])")),
    ("a GitHub token", re.compile(r"\b(?:ghp|gho|ghu|ghs|ghr|github_pat)_[A-Za-z0-9_]{20,}\b")),
    ("an AWS access key", re.compile(r"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")),
    ("an API key", re.compile(r"\bsk-(?:ant-|proj-)?[A-Za-z0-9_\-]{24,}\b")),
    ("a JSON web token", re.compile(r"\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")),
    ("a connection string with a password", re.compile(r"(?i)\b(?:password|pwd)\s*=\s*[^;\s'\"]{4,}")),
    ("a secret assignment", re.compile(r"(?i)\b(?:api[_-]?key|secret|token|client[_-]?secret)\b\s*[:=]\s*['\"]?[A-Za-z0-9_\-/+=]{16,}")),
    ("a national identity number", re.compile(r"(?<!\d)[12]\d{9}(?!\d)")),
    ("an IBAN", re.compile(r"\b[A-Z]{2}\d{2}(?:\s?[A-Z0-9]{4}){3,7}\b")),
    ("a card number", re.compile(r"(?<!\d)(?:\d[ -]?){13,19}(?!\d)")),
]

MENTION = re.compile(r"(?<![\w@])@((?:\"[^\"]+\")|(?:[^\s\"]+))")


def _luhn(digits):
    s, alt = 0, False
    for ch in reversed(digits):
        d = int(ch)
        if alt:
            d *= 2
            if d > 9:
                d -= 9
        s += d
        alt = not alt
    return s % 10 == 0


def _iban_ok(raw):
    s = raw.replace(" ", "")
    s = s[4:] + s[:4]
    try:
        return int("".join(str(int(ch, 36)) for ch in s)) % 97 == 1
    except ValueError:
        return False


def find_secret(text):
    """The kind of the first secret found, or None."""
    for kind, rx in PATTERNS:
        for m in rx.finditer(text):
            digits = re.sub(r"\D", "", m.group(0))
            if kind == "a card number" and not (len(digits) in (15, 16) and digits[0] in "3456" and _luhn(digits)):
                continue
            if kind == "a national identity number" and not _luhn(digits):
                continue
            if kind == "an IBAN" and not _iban_ok(m.group(0)):
                continue
            return kind
    return None


def scan_prompt(prompt, cwd):
    """None when the prompt may go; otherwise the reason it is refused (no secret value in it)."""
    kind = find_secret(prompt)
    if kind:
        return "the prompt carries %s; remove it and send again" % kind
    for m in MENTION.finditer(prompt):
        raw = m.group(1).strip('"').rstrip(".,;:)")
        if not raw or raw.startswith("http") or "/" not in raw and "\\" not in raw and "." not in raw:
            continue                                   # @someone, not a file
        path = raw if os.path.isabs(raw) else os.path.join(cwd or ".", raw)
        if os.path.islink(path):
            return "the mention %s is a link: attach the file it points to" % raw
        if os.path.isdir(path):
            return "the mention %s is a folder: name the files" % raw
        if not os.path.exists(path):
            continue                                   # not a file mention (an e-mail, a handle): the text scan covered it
        try:
            size = os.path.getsize(path)
            if size > MAX_MENTION_BYTES:
                return "the mention %s is %d bytes, over the %d-byte scan limit: attach a smaller excerpt" % (raw, size, MAX_MENTION_BYTES)
            with open(path, "rb") as f:
                body = f.read(MAX_MENTION_BYTES + 1).decode("utf-8", errors="replace")
        except OSError:
            return "the mention %s cannot be read, so it cannot be scanned" % raw
        kind = find_secret(body)
        if kind:
            return "the mentioned file %s carries %s" % (raw, kind)
    return None
