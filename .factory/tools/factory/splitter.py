"""The command splitter: turns one Bash tool command into the simple commands it would run, so the guard judges each one.

It understands quoting, escapes, the operators ; && || | & and newlines, grouping with ( ) and { }, command substitution
$( ) and back-quotes, redirections with their targets, here-documents, leading variable assignments and the wrappers that
run another command (bash -c, sh -c, env, xargs, timeout, nohup, time, eval, exec, command, builtin). Anything it cannot
read raises SplitError, and the guard denies the call: a command the splitter cannot read is never allowed.
"""
from dataclasses import dataclass, field

OPERATORS = (";", "&&", "||", "|&", "|", "&", "\n")
REDIRECT_OPS = ("&>>", "&>", ">>", ">|", ">&", "<<<", "<<-", "<<", "<>", "<&", ">", "<")
SHELLS = {"bash", "sh", "zsh", "dash", "ksh"}
PASS_THROUGH = {"env", "nohup", "time", "command", "builtin", "exec", "nice", "stdbuf", "sudo", "doas", "xargs", "timeout"}
MAX_DEPTH = 6


class SplitError(ValueError):
    """The command cannot be read with certainty."""


@dataclass
class SimpleCommand:
    argv: list
    redirects: list = field(default_factory=list)      # (operator, target) for each redirection to or from a file
    assignments: list = field(default_factory=list)    # NAME=value words before the program
    heredoc_into: bool = False                          # stdin comes from a here-document

    @property
    def program(self):
        if not self.argv:
            return ""
        name = self.argv[0].replace("\\", "/").rsplit("/", 1)[-1].lower()
        return name[:-4] if name.endswith(".exe") else name


def split(command, _depth=0):
    """Returns every SimpleCommand the text would run, nested substitutions and wrapped commands included."""
    if _depth > MAX_DEPTH:
        raise SplitError("nesting deeper than %d" % MAX_DEPTH)
    words, heredoc_bodies, substitutions = _lex(command, _depth)
    out = []
    for cmd in _group(words):
        out.extend(_unwrap(cmd, heredoc_bodies, _depth))
    for sub in substitutions:
        out.extend(split(sub, _depth + 1))
    return out


# ---------- the lexer: words, operators and redirections, with the bodies of here-documents set aside ----------

class _Word(str):
    """A word, with whether any part of it was quoted (a quoted operator is a plain word)."""
    quoted = False


def _lex(text, depth):
    words, bodies, subs = [], [], []
    pending_heredocs = []
    i, n = 0, len(text)
    cur, cur_quoted, in_word = [], False, False

    def end_word():
        nonlocal cur, cur_quoted, in_word
        if in_word:
            w = _Word("".join(cur)); w.quoted = cur_quoted
            words.append(w)
        cur, cur_quoted, in_word = [], False, False

    while i < n:
        c = text[i]
        if c == "\\":
            if i + 1 < n and text[i + 1] == "\n":
                i += 2; continue
            if i + 1 >= n:
                raise SplitError("a trailing backslash")
            cur.append(text[i + 1]); in_word = True; cur_quoted = True; i += 2; continue
        if c == "'":
            j = text.find("'", i + 1)
            if j < 0:
                raise SplitError("an unclosed single quote")
            cur.append(text[i + 1:j]); in_word = True; cur_quoted = True; i = j + 1; continue
        if c == '"':
            i, part = _double_quoted(text, i + 1, subs)
            cur.append(part); in_word = True; cur_quoted = True; continue
        if c == "$" and text.startswith("$(", i) and not text.startswith("$((", i):
            j = _matching_paren(text, i + 2)
            subs.append(text[i + 2:j]); cur.append("$(...)"); in_word = True; i = j + 1; continue
        if c == "$" and text.startswith("$((", i):
            j = text.find("))", i + 3)
            if j < 0:
                raise SplitError("an unclosed arithmetic expansion")
            cur.append("0"); in_word = True; i = j + 2; continue
        if c == "`":
            j = text.find("`", i + 1)
            if j < 0:
                raise SplitError("an unclosed back-quote")
            subs.append(text[i + 1:j]); cur.append("$(...)"); in_word = True; i = j + 1; continue
        if c == "#" and not in_word:
            j = text.find("\n", i)
            i = n if j < 0 else j; continue
        if c in " \t\r":
            end_word(); i += 1; continue
        if c == "\n":
            end_word(); words.append("\n"); i += 1
            if pending_heredocs:
                i = _read_heredocs(text, i, pending_heredocs, bodies); pending_heredocs = []
            continue
        op = _operator_at(text, i)
        if op:
            if op in REDIRECT_OPS and in_word and "".join(cur).isdigit():
                cur, in_word = [], False            # 2>file: the descriptor number belongs to the redirection
            end_word()
            words.append(op); i += len(op)
            if op in ("<<", "<<-"):
                j = i
                while j < n and text[j] in " \t":
                    j += 1
                k, delim = j, []
                while k < n and text[k] not in " \t\n;|&<>()":
                    delim.append(text[k]); k += 1
                raw = "".join(delim)
                if not raw:
                    raise SplitError("a here-document with no delimiter")
                pending_heredocs.append((raw.strip("'\""), op == "<<-"))
                w = _Word("<heredoc>"); w.quoted = True
                words.append(w); i = k
            continue
        if c in "()":
            end_word(); words.append(c); i += 1; continue
        if c in "{}" and not in_word:
            if c == "{" and i + 1 < n and text[i + 1] not in " \t\n;":
                cur.append(c); in_word = True; i += 1; continue
            words.append(c); i += 1; continue
        cur.append(c); in_word = True; i += 1
    end_word()
    if pending_heredocs:
        raise SplitError("a here-document with no body")
    return words, bodies, subs


def _double_quoted(text, i, subs):
    out = []
    n = len(text)
    while i < n:
        c = text[i]
        if c == '"':
            return i + 1, "".join(out)
        if c == "\\" and i + 1 < n and text[i + 1] in '"\\$`\n':
            out.append(text[i + 1]); i += 2; continue
        if c == "$" and text.startswith("$(", i) and not text.startswith("$((", i):
            j = _matching_paren(text, i + 2)
            subs.append(text[i + 2:j]); out.append("$(...)"); i = j + 1; continue
        if c == "`":
            j = text.find("`", i + 1)
            if j < 0:
                raise SplitError("an unclosed back-quote")
            subs.append(text[i + 1:j]); out.append("$(...)"); i = j + 1; continue
        out.append(c); i += 1
    raise SplitError("an unclosed double quote")


def _matching_paren(text, i):
    depth, n = 1, len(text)
    while i < n:
        c = text[i]
        if c == "\\":
            i += 2; continue
        if c == "'":
            j = text.find("'", i + 1)
            if j < 0:
                raise SplitError("an unclosed single quote")
            i = j + 1; continue
        if c == '"':
            i, _ = _double_quoted(text, i + 1, [])
            continue
        if c == "(":
            depth += 1
        elif c == ")":
            depth -= 1
            if depth == 0:
                return i
        i += 1
    raise SplitError("an unclosed command substitution")


def _operator_at(text, i):
    for op in REDIRECT_OPS + ("&&", "||", "|&", ";", "|", "&"):
        if text.startswith(op, i):
            return op
    return None


def _read_heredocs(text, i, pending, bodies):
    for delim, strip_tabs in pending:
        lines = []
        while True:
            if i >= len(text):
                raise SplitError("a here-document that never ends (%s)" % delim)
            j = text.find("\n", i)
            line = text[i:] if j < 0 else text[i:j]
            i = len(text) if j < 0 else j + 1
            check = line.lstrip("\t") if strip_tabs else line
            if check.rstrip("\r") == delim:
                break
            lines.append(line)
        bodies.append("\n".join(lines))
    return i


# ---------- grouping words into simple commands ----------

def _group(words):
    cmds, cur = [], []
    for w in words:
        if not getattr(w, "quoted", False) and w in OPERATORS + ("(", ")", "{", "}"):
            if cur:
                cmds.append(cur)
            cur = []
            continue
        cur.append(w)
    if cur:
        cmds.append(cur)
    return cmds


def _build(words):
    cmd = SimpleCommand(argv=[])
    k = 0
    while k < len(words):
        w = words[k]
        if not getattr(w, "quoted", False) and w in REDIRECT_OPS:
            if k + 1 >= len(words):
                raise SplitError("a redirection with no target")
            target = words[k + 1]
            if w in ("<<", "<<-"):
                cmd.heredoc_into = True
            elif w in (">&", "<&") and str(target).isdigit():
                pass                                     # 2>&1: no file involved
            else:
                cmd.redirects.append((str(w), str(target)))
            k += 2
            continue
        if not cmd.argv and "=" in w and not w.startswith("=") and w.split("=", 1)[0].replace("_", "a").isalnum():
            cmd.assignments.append(str(w)); k += 1; continue
        cmd.argv.append(str(w)); k += 1
    return cmd


def _unwrap(words, heredoc_bodies, depth):
    cmd = _build(words)
    out = [cmd]
    if not cmd.argv:
        return out
    prog, args = cmd.program, cmd.argv[1:]
    inner = None
    if prog in SHELLS:
        if "-c" in args:
            idx = args.index("-c")
            if idx + 1 >= len(args):
                raise SplitError("%s -c with no command" % prog)
            inner = args[idx + 1]
        elif cmd.heredoc_into and heredoc_bodies:
            inner = heredoc_bodies.pop(0)
        elif not [a for a in args if not a.startswith("-")]:
            raise SplitError("%s reading commands from standard input" % prog)
    elif prog == "eval":
        inner = " ".join(args)
    elif prog in PASS_THROUGH:
        rest = _after_options(prog, args)
        if rest:
            inner_words = []
            for a in rest:
                w = _Word(a); w.quoted = True
                inner_words.append(w)
            out.extend(_unwrap(inner_words, heredoc_bodies, depth))
    if inner is not None:
        out.extend(split(inner, depth + 1))
    return out


def _after_options(prog, args):
    """The wrapped command's words, after the wrapper's own options and assignments."""
    i = 0
    if prog == "timeout":
        while i < len(args) and args[i].startswith("-"):
            i += 1
        i += 1                                           # the duration
    elif prog == "env":
        while i < len(args) and (args[i].startswith("-") or "=" in args[i]):
            i += 1
    elif prog in ("nice", "stdbuf", "xargs", "sudo", "doas", "time", "nohup", "command", "builtin", "exec"):
        takes_value = {"xargs": {"-I", "-n", "-P", "-L", "-d", "-E", "-s"}, "nice": {"-n"}, "sudo": {"-u", "-g"}}.get(prog, set())
        while i < len(args) and args[i].startswith("-"):
            i += 2 if args[i] in takes_value else 1
    return args[i:]
