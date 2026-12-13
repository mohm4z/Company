"""command_guard.py — the one PreToolUse hook of the repository (.claude/settings.json), TSK-33, the lead 2026-10-16.

CLAUDE.md «Workers — who does what»: the main session writes specs and code, rules and reviews; running things is a worker's
— a live check of the running app, a port check, a build or a test suite, a kit script, a push, starting or stopping a process
(Haiku), a read of a web page (Sonnet). the lead, the same day: «we need a generic hook for these matters … few hooks, and
those hooks make sure from all these things at once». So every rule lives in one file, command_guard.json, and this hook reads
it for every tool call:

- an Agent call (from anyone) must name its worker's model — sonnet or haiku, or opus for a lane's coder described «Lane <n>
  Opus …» (the old worker_model_guard.py, 2026-10-15: a worker given no model inherits the main session's Opus);
- a call made by a worker carries agent_id in the hook's input (probed 2026-10-16) and is otherwise allowed;
- a main-session call is refused when it matches a tool rule, or when one of its commands matches a command rule and is not
  one of the fallbacks the rules allow the main session. A command line is cut into its commands (`&&`, `||`, `;`, `|`, new
  lines), a heredoc's body is skipped, every rule is anchored to the start of a command, and a leading `cd …`, `VAR=value`, `env`, `timeout N` or
  PowerShell `Set-Location`/`$env:` is passed over, so «cd x && dotnet test» is caught and «grep "dotnet test" file» is not.

A refusal names the owner and the reason, so the next step is a worker's brief. It prints nothing for an allowed call.

a work item (lane 344, the lead 2026-11-05: «a refused token stops everything except reading»): before those rules, for the main session and
for workers alike, the token's state through token_probe.py. Refused: every call the matcher sends here is denied but a shell line of
command_guard.json's token_refused commands alone. Silent: allowed, the session's first such call carrying one warning. A failure inside the
probe is silent, never a block.

the lead, 2026-11-13 (a review that found 12 of 15 dangerous calls let through), four protections more:
- for everyone, workers included: never a force-push, a skipped hook, `git add -A`, a hard reset or a clean; never a process
  stopped by its name; never a publish to a cloud store (an Artifact, the documents connector) — `everyone_*_rules`;
- a worker never runs git add, commit, stash, checkout, reset, restore, rebase or merge, and never writes a file inside the primary
  checkout (a lane's coder writes in its own worktree, outside it) — `worker_command_rules`, `worker_writes`;
- for everyone, since 2026-11-29: no new entry at the top of the primary checkout or of a lane's worktree — a work file goes to the work
  root (`top_level`); the repository holds code only;
- the secret files (`secret_files`) are read, printed and edited by no one, through a shell or through Read, Grep, Write and Edit;
  Read and Grep come to this hook for that alone and skip the token's check, so reading stays allowed while Azure refuses the token;
- a command wrapped in `bash -c`, `powershell -Command`, `cmd /c` or `start`, or written `git -C <folder>`, is judged by what it
  runs; `docker`, `start`, `Start-Job`, `wmic` and running a built app (`dotnet <file>.dll`) are Haiku's; a web read is Sonnet's.

the lead, 2026-11-27 (a `dotnet restore --force` left a NuGet package half written and every build failing): clearing a cache —
`dotnet nuget locals … --clear`, a restore or build with `--force`, `RestoreForce`/`RestoreNoCache`, deleting a NuGet folder — is
answered «ask» for everyone, workers included (`everyone_ask_rules`), so it runs only when he approves the prompt. A call some other
rule refuses is still refused: the ask is given last.

item 31 (the lead, 2026-12-13): a task runs in the developer's own session, with no second session bound to it, so this hook holds the
task's files: a write inside a task's worktree is judged by that task's binding, and a session that works on a task writes nothing
else in the clone (check_task_write).
"""
import json, os, re, shlex, subprocess, sys

sys.dont_write_bytecode = True   # git_pointer.py and token_probe.py are loaded from source: no __pycache__ is left in the kit
KIT_ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)   # git_pointer and token_probe live beside this hook
import git_pointer   # the guard's own: never through token_probe, whose failure must not block (T5)
RULES = os.path.join(KIT_ROOT, "tools", "guards", "command-rules.json")
SHELLS = {"Bash", "PowerShell"}
LEAD = re.compile(r"^(?:(?:[\w.]+\\)?(?:cd|Set-Location|pushd)\s+\S+|\w+=\S*|\$env:\w+\s*=\s*\S+|env|timeout\s+\d+[smh]?|exec|time|command)\s*")
HEREDOC = re.compile(r"(?<!<)<<(?!<)-?\s*(['\"]?)(\w+)\1")   # never Bash's here-string <<<, a word given on stdin (Lane 954, fix 5)
WRAPPERS = [re.compile(p, re.I) for p in (r"^(?:bash|sh|zsh)(?:\.exe)?\s+(?:-\w+\s+)*-c\s+(.+)$",
                                         r"^(?:powershell|pwsh)(?:\.exe)?\s+(?:-(?!c\b|command\b)\w+(?:\s+(?!-)\S+)?\s+)*-(?:command|c)\s+(.+)$",
                                         r"^cmd(?:\.exe)?\s+/[ck]\s+(.+)$",
                                         r"^start\s+(?:\"[^\"]*\"\s+)?(?:/\w+\s+)*(.+)$")]
GIT_OPTIONS = re.compile(r"^git((?:\s+-[Cc]\s+(?:\"[^\"]*\"|'[^']*'|\S+))+)(?=\s)")
READERS = {"Read", "Grep"}
WRITERS = {"Write", "Edit", "NotebookEdit"}
# The checkout guarded: the product's root, which holds the kit in its .factory folder (<root>/.factory/tools/hooks/this file).
ROOT = os.path.normcase(os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..")))
warning = None   # the one warning of a silent token: said with whatever this call answers, in its one JSON object
asking = None    # the reason of an everyone_ask_rules match: answered «ask» only when no rule refuses the call


def spoken():
    return {"systemMessage": warning} if warning else {}


def decide(decision, reason):
    print(json.dumps({**spoken(), "hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": decision,
                                                         "permissionDecisionReason": f"command_guard: {reason}"}}))
    sys.exit(0)


def deny(reason):
    decide("deny", reason)


def drop_heredocs(text, shell="bash"):
    """The lines of every heredoc's body are data for the command that reads them, never commands. A `<<` inside quotes is text, not a
    heredoc's marker, so the lines after `echo 'syntax: <<EOF'` stay commands (Lane 954, fix 4)."""
    kept, end = [], None
    for line in text.splitlines():
        if end is not None:
            if line.strip() == end: end = None
            continue
        kept.append(line)
        masked = masked_quotes(line, shell)
        found = next((marker for marker in HEREDOC.finditer(line) if masked.startswith("<<", marker.start())), None)
        if found: end = found.group(2)
    return "\n".join(kept)


# `&&`, `||`, `;`, `|`, Bash's `|&` (one pipe, stderr with stdout), a new line, PowerShell's `if ($?) {`, and a single `&`, which ends a
# command as `;` does (Bash runs the one before it in the background): never the `&` of a redirection — `&>`, `>&` (Lane 954, fixes 4, 5)
SEPARATORS = re.compile(r"&&|\|\||\|&|(?<![>&|])&(?![>&])|[;|\n]|\bif\s*\(\$\?\)\s*\{")
BACKGROUND = "&"                 # the list before it runs in a subshell in Bash and PowerShell, so its cd moves no folder after it
LIST_ENDS = {";", "\n", "&"}     # what ends a list: the separators between are `&&`, `||`, `|`, `|&` and `if ($?) {`, inside one list


UNKNOWN = "unknown"   # a line judged for every shell at once (commands_of): Bash's backslash escapes only inside double quotes there
ESCAPE = {"bash": "\\", "powershell": "`", UNKNOWN: "\\"}   # each shell's escape inside double quotes; cmd has none there
ESCAPES_OUTSIDE_QUOTES = {"bash", "powershell"}   # Bash's backslash and PowerShell's backtick escape outside quotes too


def masked_quotes(text, shell="bash"):
    """The text with every quoted character replaced by x, so a separator, a `>` or a space inside quotes is never read as the shell's.
    Inside double quotes the shell's own escape (Bash's backslash, PowerShell's backtick) keeps the next character, a quote included,
    and does so outside quotes too, so Bash's `echo a \\& b` is one command (Lane 954, fix 5); a backslash is PowerShell's and cmd's
    folder separator, never an escape, so `Set-Location "C:\\x\\"; mkdir change-9` is two commands (Lane 954, fix 3). A line of a shell not
    known (UNKNOWN) keeps a backslash outside quotes as it is, so a PowerShell or cmd folder's last backslash never hides a separator."""
    escape, masked, quote, index = ESCAPE.get(shell), [], None, 0
    while index < len(text):
        char = text[index]
        if char == escape and index + 1 < len(text) and (quote == '"' or (not quote and shell in ESCAPES_OUTSIDE_QUOTES)):
            masked += [char if not quote else "x", "x"]
            index += 2
            continue
        if quote:
            masked.append("x")
            if char == quote: quote = None
        else:
            if char in "\"'": quote = char
            masked.append(char)
        index += 1
    return "".join(masked)


def cut_at_separators(text, shell="bash"):
    """(piece, the separator that ends it — "" for the last) for each piece of the line cut at its separators (`&&`, `||`, `;`, `|`, `|&`, a
    single `&`, a new line, PowerShell's `if ($?) {`) — never at one inside quotes or escaped, read as `shell` reads them: `grep "a\\|taskkill"
    file` is one command, a search, not a taskkill (2026-11-13, a false refusal reported by a session)."""
    masked, start = masked_quotes(text, shell), 0
    for found in SEPARATORS.finditer(masked):
        yield text[start:found.start()], found.group(0)
        start = found.end()
    yield text[start:], ""


def split_outside_quotes(text, shell="bash"):
    """The line's pieces, cut_at_separators without the separators."""
    for piece, _ in cut_at_separators(text, shell): yield piece


def commands_of(line, depth=0):
    """Every command of a shell line, its leading cd, variables and the like passed over. A wrapped command (`bash -c`,
    `powershell -Command`, `cmd /c`, `start`) is yielded, and so is every command inside it; `git -C <folder>` reads as `git`. The line's
    shell is not known here, so it is cut as UNKNOWN: a separator after a backslash is still one, and the command after it is judged."""
    text = drop_heredocs(line, UNKNOWN)
    for raw in split_outside_quotes(text, UNKNOWN):
        raw = raw.strip().strip("(){}").strip()
        while True:
            shorter = LEAD.sub("", raw, count=1).strip()
            if shorter == raw: break
            raw = shorter
        part = raw.strip("\"'").strip()
        if not part: continue
        part = GIT_OPTIONS.sub("git", part.replace("\\", "/"))
        yield part
        for wrapper in WRAPPERS:
            inner = wrapper.match(raw)   # the quotes kept, so a wrapped line keeps its own quotes to be taken off whole
            if inner and depth < 3:
                wrapped = inner.group(1).strip()
                if len(wrapped) > 1 and wrapped[0] == wrapped[-1] and wrapped[0] in "\"'": wrapped = wrapped[1:-1]
                yield from commands_of(wrapped, depth + 1)
                break


def read_only_line(line, allowed):
    """A1: the line is only exact commands of the list, joined by a literal &&; spaces and tabs around each are trimmed, and nothing else is.
    The whole line and every command commands_of finds are both held to it: no argument, quote, escape, redirection, substitution or new line."""
    if "\n" in line or "\r" in line: return False
    written = [part.strip(" \t") for part in line.split("&&")]
    return all(part in allowed for part in written) and all(command in allowed for command in commands_of(line))


def token_answer():
    """token_probe's state and reason, and the module; anything wrong with the probe itself is silent (R8): the hook's onFailure would block every session."""
    try:
        import token_probe
        state, reason = token_probe.answer()
        return state, reason, token_probe
    except Exception as error:
        return "silent", f"تعذّر فحص token ({type(error).__name__}).", None


def warn_now(probe, session):
    """R8: with no module, or a memory that fails, there is no memory of the session: a broken kit warns on every call, and never blocks one."""
    try:
        return probe is None or probe.first_warning(session)
    except Exception:
        return True


def check_token(call, rules):
    global warning
    state, reason, probe = token_answer()
    if state == "refused":
        tool = call.get("tool_name") or ""
        if tool in SHELLS and read_only_line(str((call.get("tool_input") or {}).get("command") or ""), rules["commands"]): return
        deny(f"رفض Azure token هذا الجهاز، فلا عمل غير القراءة حتى يُصلَح. {reason} الحل: صلاحية «{probe.SCOPE}» في token المطوّر: "
             f".factory/docs/dev-cycle.md، فقرة «Your token». ثم اسأل من جديد: python .factory/tools/hooks/token_probe.py. الممنوع الآن: {tool}.")
    if state == "silent" and warn_now(probe, call.get("session_id")):
        warning = f"تعذّر فحص token هذا الجهاز في Azure، والعمل مستمر: {reason} إن رفض Azure كتابة فسيتوقف kit عندها."


def check_agent(given, rules):
    models = rules["agent_models"]
    model = str(given.get("model") or "").strip().lower()
    description = str(given.get("description") or "").strip()
    if model in models["allowed"]: return
    if model == models["coder_model"] and re.match(models["coder_description"], description): return
    why = "no model was given, so it would inherit the main session's Opus" if not model else f"model «{model}» is not allowed here"
    deny(f"refused — {why}. CLAUDE.md «Workers»: pass model \"sonnet\" for a search, a read or a review, model \"haiku\" to run a "
         f"script or a command; \"opus\" only for a lane's coder, described «Lane <n> Opus …».")


def check_everyone(call, rules):
    """The rules that hold for the main session and for every worker alike. A rule missing from the file is no rule."""
    global asking
    tool = call.get("tool_name") or ""
    given = call.get("tool_input") or {}
    for rule in rules.get("everyone_tool_rules", []):
        if re.search(rule["tools"], tool):
            deny(f"refused — {tool}: {rule['reason']}.")
    secrets = rules.get("secret_files")
    secret = re.compile(secrets["names"]) if secrets else None
    if secret and (tool in READERS or tool in WRITERS):
        named = " ".join(str(given.get(key) or "") for key in ("file_path", "notebook_path", "path", "glob"))
        if secret.search(named):
            deny(f"refused — {tool} on «{named.strip()[:120]}»: {secrets['reason']}.")
    if tool not in SHELLS: return
    let_through = [re.compile(p) for p in (secrets or {}).get("allowed_commands", [])]
    worker_rules = rules.get("worker_command_rules", []) if call.get("agent_id") else []
    for command in commands_of(str(given.get("command") or "")):
        if secret and secret.search(command) and not any(p.search(command) for p in let_through):
            deny(f"refused — «{command[:120]}»: {secrets['reason']}.")
        for rule in rules.get("everyone_command_rules", []) + worker_rules:
            if any(re.search(p, command, re.I) for p in rule["commands"]):
                deny(f"refused — «{command[:120]}»: {rule['reason']}.")
        for rule in rules.get("everyone_ask_rules", []):
            if asking is None and any(re.search(p, command, re.I) for p in rule["commands"]):
                asking = f"«{command[:120]}» clears a cache: {rule['reason']}."


def check_worker_write(call, rules):
    """A worker writes no file inside the primary checkout (found from this file's own checkout, so a hook loaded from a lane's worktree
    guards the primary, not the lane); a lane's coder writes in its own worktree, outside it."""
    writes = rules.get("worker_writes")
    given = call.get("tool_input") or {}
    path = str(given.get("file_path") or given.get("notebook_path") or "")
    if not writes or not path: return
    where = os.path.normcase(os.path.abspath(os.path.join(str(call.get("cwd") or os.getcwd()), path)))
    inside = inside_of(where, PRIMARY)
    allowed = any(inside_of(where, os.path.normcase(os.path.join(PRIMARY, part))) for part in writes.get("allowed_inside", []))
    if inside and not allowed:
        deny(f"refused — a worker writing «{path[:120]}»: {writes['reason']}.")


FOUND = git_pointer.primary_of(ROOT)   # A1's rule, read once in git_pointer.py: the probe reads the same (A26)
DISCOVERED = os.path.normcase(FOUND) if FOUND else None   # one discovery for check_worker_write and check_top_level: a hook loaded from a lane's worktree still guards the primary
PRIMARY = DISCOVERED or ROOT     # none found (A1): this file's checkout is the one root, and no lanes folder beside it is one


def place(path, folder):
    """The full path a target names: relative to <folder>, Git Bash's /f/… read as F:/…, normalised and case-folded."""
    text = path.replace(chr(92), "/")
    if os.name == "nt":
        drive = re.match(r"^/([A-Za-z])(?:/|$)", text)
        if drive: text = drive.group(1) + ":" + text[2:]
    return os.path.normcase(os.path.abspath(os.path.join(folder, text)))


def inside_of(where, folder):
    return where == folder or where.startswith(folder + os.sep)


CHANGE_FOLDER = re.compile(r"^(?:[\w.]+\\)?(cd|chdir|Set-Location|pushd|popd)(?=[\s<>]|$)", re.I)   # the verb alone, its module before it allowed: folder_named reads its words
FOLDER_VALUED = {"path", "literalpath", "stackname"}   # Set-Location's and Push-Location's options whose next word is their value
OTHER_LEAD = re.compile(r"^(?:\w+=\S*|\$env:\w+\s*=\s*\S+|env|timeout\s+\d+[smh]?|exec|time|command)\s*")
REDIRECT = re.compile(r"(?<![-=>|])\d*>>?(?!&)\s*([^\s<>|&]+)")   # a target ends at the next unquoted < > | &: «>a.log>b.log» opens two files
BASH_REDIRECT = re.compile(r"(?<![-=>|])\d*>>?(?!&)\s*((?:\\.|[^\s\\<>|&])+)")   # Bash: «docs\ notes.log» is one word, its space escaped
ARRAY = "\0"   # joins the elements of a PowerShell list (a,b) inside one word, until command_targets takes them apart
DESCRIPTOR = re.compile(r"\d*>&\S*")
NOT_A_FILE = re.compile(r"^(?:/dev/\w+|\$null|nul|&.*)$", re.I)
UNKNOWN_TARGET = re.compile(r"[$%`~*?]")   # a variable, a substitution, a home or a pattern: the hook cannot say where it lands, so it never guesses
VALUED = {   # per command, the option names whose next word is their value, not an operand
    "mkdir": {"m", "mode", "path", "name"}, "md": {"path", "name"}, "touch": {"d", "r", "t", "date", "reference"}, "tee": set(),
    "new-item": {"path", "name", "itemtype", "type", "value"},
    "out-file": {"filepath", "path", "literalpath", "encoding", "width", "inputobject"},
    "set-content": {"filepath", "path", "literalpath", "value", "encoding", "filter", "include", "exclude", "stream"},
    "add-content": {"filepath", "path", "literalpath", "value", "encoding", "filter", "include", "exclude", "stream"},
    "cp": {"t", "target-directory", "S", "suffix", "destination", "path", "literalpath", "filter", "include", "exclude"},   # -S a suffix; -s a link, a switch
}
VALUED["mv"] = VALUED["copy-item"] = VALUED["move-item"] = VALUED["cp"]
FILE_OPTIONS = {name: ("filepath", "path", "literalpath") for name in ("out-file", "set-content", "add-content")}


HELD = {" ": "\ue000", "\t": "\ue001", '"': "\ue002", "'": "\ue003", ",": "\ue004"}   # what a PowerShell backtick keeps from cutting a word
GIVEN_BACK = str.maketrans({held: char for char, held in HELD.items()})


def powershell_escapes(text):
    """The text with PowerShell's backtick escapes taken off: outside single quotes a backtick takes the next character as itself, so
    «notes` file.md» is the one name «notes file.md» (Lane 954, fix 4). A space, tab, quote or comma it keeps is held as a private
    character until the words are cut, then given back (GIVEN_BACK)."""
    kept, quote, index = [], None, 0
    while index < len(text):
        char = text[index]
        if char == "`" and quote != "'" and index + 1 < len(text):
            kept.append(HELD.get(text[index + 1], text[index + 1]))
            index += 2
            continue
        if quote:
            if char == quote: quote = None
        elif char in "\"'":
            quote = char
        kept.append(char)
        index += 1
    return "".join(kept)


def split_words(text, shell="bash"):
    """A command's words as its shell reads them: Bash takes a backslash as an escape («docs\\ notes» is one word); PowerShell and cmd take it
    as a folder separator, PowerShell's backtick is its escape, and its comma joins a list (a.txt,b.txt — one word, its elements joined by ARRAY)."""
    import shlex
    try:
        if shell == "bash": return shlex.split(text, posix=True)
        text = text.replace(chr(92), "/")
        if shell != "powershell": return shlex.split(text, posix=True)
        lexer = shlex.shlex(powershell_escapes(text), posix=True, punctuation_chars=",")
        lexer.whitespace_split = True
        words, joined = [], False
        for token in lexer:
            if token and set(token) == {","}:
                joined = bool(words)
                continue
            token = token.translate(GIVEN_BACK)
            if joined: words[-1] += ARRAY + token
            else: words.append(token)
            joined = False
        return words
    except ValueError:
        return text.split()


def bash_word(text):
    """One Bash word as Bash reads it, its quotes and escapes taken off."""
    import shlex
    try:
        return "".join(shlex.split(text, posix=True))
    except ValueError:
        return text.strip("\"'")


def split_options(words, valued):
    """(operands, named): a word that starts with `-` is an option — `-Name value`, `-Name:value`, `--name=value` — and takes the next word only
    when the command's list says it has a value; every other word is an operand."""
    operands, named, index = [], {}, 0
    while index < len(words):
        word = words[index]
        index += 1
        if word == "--":   # the end of the options: every word after it is an operand, `-notes` included
            operands += words[index:]
            break
        if len(word) > 1 and word[0] == "-" and not word[1].isdigit():
            name, value = word.lstrip("-"), None
            for mark in (":", "="):
                if mark in name: name, value = name.split(mark, 1); break
            if len(name) > 1: name = name.lower()   # a short option keeps its case: cp's -s is a switch, its -S takes a value
            if value is None and name in valued and index < len(words):
                value, index = words[index], index + 1
            named.setdefault(name, []).append(value)
        else:
            operands.append(word)
    return operands, named


def command_targets(words, folder):
    """The paths one command (already cut at its separators, its cd passed over) may create or fill, as text, with the folder they are relative to."""
    if not words: return []
    name = os.path.basename(words[0]).lower()
    if name.endswith(".exe"): name = name[:-4]
    if name not in VALUED: return []
    operands, named = split_options(words[1:], VALUED[name])

    def each(found):   # a PowerShell list's elements, each a path of its own
        return [part for word in found for part in word.split(ARRAY) if part]

    def values(*keys):
        return each(value for key in keys for value in named.get(key, []) if value)

    if name in ("mkdir", "md", "touch", "tee"):
        return [(path, folder) for path in each(operands) + values("path", "name")]
    if name == "new-item":
        paths, names = values("path") or each(operands[:1]), values("name")
        if names: return [((path + "/" if path else "") + item, folder) for path in (paths or [""]) for item in names]
        return [(path, folder) for path in paths]
    if name in FILE_OPTIONS:
        return [(path, folder) for path in (values(*FILE_OPTIONS[name]) or each(operands[:1]))]
    destinations = values("destination", "t", "target-directory")
    sources = each(operands) + values("path", "literalpath")
    if not destinations:
        if not operands: return []
        destinations, sources = each(operands[-1:]), each(operands[:-1]) + values("path", "literalpath")
    found = []
    for destination in destinations:
        into = destination.endswith("/") or os.path.isdir(place(destination, folder))   # a folder: each source lands inside it, by its own name
        found += [(destination.rstrip("/") + "/" + os.path.basename(source.rstrip("/")), folder) for source in sources] if into and sources else [(destination, folder)]
    return found


def without_redirections(text, masked, shell):
    """The text with its redirections and descriptors blanked out, so its words are the command's own: `mkdir x 2>&1` has the one operand."""
    words = list(text)
    for cut in [*(BASH_REDIRECT if shell == "bash" else REDIRECT).finditer(masked), *DESCRIPTOR.finditer(masked)]:
        words[cut.start():cut.end()] = " " * (cut.end() - cut.start())
    return "".join(words)


def folder_named(text, shell):
    """The folder the words after a cd, Set-Location or pushd name, read as its shell reads them — quotes and Bash's escapes taken off, its
    redirections cut out, its options passed over (`--` ends them): -Path or -LiteralPath, else the first operand; "" when none is named."""
    operands, named = split_options(split_words(without_redirections(text, masked_quotes(text, shell), shell), shell), FOLDER_VALUED)
    given = [value for key in ("path", "literalpath") for value in named.get(key, []) if value]
    return (given or operands or [""])[0]


def redirect_targets(text, masked, folder, shell):
    """The files the redirections of one command open, (path, folder); `2>&1`, /dev/null, $null and NUL are none."""
    found = []
    for found_redirect in (BASH_REDIRECT if shell == "bash" else REDIRECT).finditer(masked):
        raw = text[found_redirect.start(1):found_redirect.end(1)]
        target = bash_word(raw) if shell == "bash" else (powershell_escapes(raw).translate(GIVEN_BACK) if shell == "powershell" else raw).strip("\"'")
        if target and not NOT_A_FILE.match(target): found.append((target, folder))
    return found


TOUCH_VALUED = {"truncate": {"s", "size", "r", "reference"}, "install": {"m", "mode", "o", "owner", "g", "group", "t", "target-directory"},
                "sed": {"e", "expression", "f", "file", "l", "line-length"},
                "remove-item": {"path", "literalpath", "filter", "include", "exclude", "stream"},
                "rename-item": {"path", "literalpath", "newname"}}
TOUCH_VALUED["ri"] = TOUCH_VALUED["del"] = TOUCH_VALUED["erase"] = TOUCH_VALUED["rd"] = TOUCH_VALUED["remove-item"]
TOUCH_VALUED["ren"] = TOUCH_VALUED["rename-item"]


def touched_targets(words, folder):
    """Item 31, for the task guard only: the paths one command deletes, empties, links, renames or edits in place — rm, rmdir, unlink,
    chmod, truncate, ln, install, dd's of=, sed -i, Remove-Item (ri, del, erase, rd), Rename-Item (ren) — as (path, folder)."""
    if not words: return []
    name = os.path.basename(words[0]).lower()
    if name.endswith(".exe"): name = name[:-4]
    args = words[1:]
    if name in ("del", "erase", "rd", "rmdir") and os.name == "nt":
        args = [word for word in args if not re.match(r"^/\w$", word)]   # cmd's switches, /q /s
    operands, named = split_options(args, TOUCH_VALUED.get(name, set()))
    values = lambda *keys: [part for key in keys for value in named.get(key, []) if value for part in value.split(ARRAY) if part]
    each = lambda found: [part for word in found for part in word.split(ARRAY) if part]
    if name in ("rm", "rmdir", "unlink", "truncate"):
        paths = operands
    elif name == "chmod":
        paths = operands[1:]
    elif name in ("ln", "install"):
        paths = values("t", "target-directory") or operands[-1:]
    elif name == "dd":
        paths = [word[3:] for word in args if word.startswith("of=")]
    elif name == "sed":
        in_place = any(word.startswith("-i") or word.startswith("--in-place") for word in args)
        paths = (operands if named.get("e") or named.get("expression") or named.get("f") or named.get("file") else operands[1:]) if in_place else []
    elif name in ("remove-item", "ri", "del", "erase", "rd", "rename-item", "ren"):
        paths = values("path", "literalpath") or each(operands[:1] if name in ("rename-item", "ren") else operands)
    else:
        return []
    return [(path, folder) for path in paths]


def shell_targets(line, cwd, shell="bash", depth=0, deep=False):
    """Every file a shell line may create, as (path, folder it is relative to), read as `shell` reads it (bash, powershell or cmd). A cd,
    Set-Location or pushd earlier in the line moves the folder for what follows, each against the folder before it (`cd -` goes back, popd
    pops, and leaves the folder `cd -` goes back to, as a cd does); a redirection of the cd itself (`cd docs>notes.md`) is opened before it
    moves; where the line leaves the folder unknown — a bare cd, `cd -` with nothing before it, an empty popd — the call's own cwd stands in.
    A list Bash or PowerShell runs in the background (`cd docs && make &`) runs in a subshell: after its `&` the folders are what they were
    where that list began; cmd's `&` runs the next command after it, in the same folder (Lane 954, fix 5). `deep` (the task guard, item 31)
    adds what a command deletes, renames or edits in place (touched_targets)."""
    here, before, stack, found = cwd, None, [], []
    listed, ended = (here, before, []), None   # the folders where the current list began, and the separator that ended the last piece
    for piece, separator in cut_at_separators(drop_heredocs(line, shell), shell):
        if ended == BACKGROUND and shell != "cmd": here, before, stack = listed[0], listed[1], list(listed[2])
        if ended in LIST_ENDS: listed = (here, before, list(stack))
        ended = separator
        text = piece.strip().strip("(){}").strip()
        while True:
            move = CHANGE_FOLDER.match(text)
            other = None if move else OTHER_LEAD.match(text)
            if not move and not other: break
            if other:
                text = text[other.end():].strip()
                continue
            verb, rest = move.group(1).lower(), text[move.end():]
            target = folder_named(rest, shell)
            found += redirect_targets(rest, masked_quotes(rest, shell), here, shell)   # the cd's own redirections open in the folder it leaves
            text = ""
            unknown = not target or UNKNOWN_TARGET.search(target)
            if verb == "popd":
                here, before = (stack.pop(), here) if stack else (cwd, before)
            elif target == "-":
                here, before = (before, here) if before else (cwd, here)
            elif verb == "pushd":
                stack.append(here)
                here, before = (cwd if unknown else place(target, here)), here
            else:
                here, before = (cwd if unknown else place(target, here)), here
        if not text: continue
        masked = masked_quotes(text, shell)
        found += redirect_targets(text, masked, here, shell)
        words = split_words(without_redirections(text, masked, shell), shell)
        found += command_targets(words, here)
        if deep: found += touched_targets(words, here)
        for wrapper, inner_shell in zip(WRAPPERS, ("bash", "powershell", "cmd", shell)):
            inner = wrapper.match(text)
            if inner and depth < 3:
                wrapped = inner.group(1).strip()
                if len(wrapped) > 1 and wrapped[0] == wrapped[-1] and wrapped[0] in "\"'": wrapped = wrapped[1:-1]
                found += shell_targets(wrapped, here, inner_shell, depth + 1, deep)
                break
    return [(path, folder) for path, folder in found if path and not UNKNOWN_TARGET.search(path)]


def check_top_level(call, rules):
    """Nothing new at the top of the primary checkout or of a lane's worktree: a work file goes to the work root, a deliverable to Docs, a
    hand-off note to handoff (the lead, 2026-11-29). The roots are the primary checkout (found from this file's own checkout, never the cwd),
    this file's checkout when it is a lane, and each folder `<primary>/../lanes/<name>` whose name the rules' pattern names; a path's checkout
    is the deepest root that holds it, so a linked checkout nested in the primary (.claude/worktrees/<name>) has its own top. A rules file
    with no `top_level` has no such rule."""
    top = rules.get("top_level")
    if not top: return
    tool, given = call.get("tool_name") or "", call.get("tool_input") or {}
    cwd = os.path.normcase(os.path.abspath(str(call.get("cwd") or os.getcwd())))
    if tool in WRITERS:
        path = str(given.get("file_path") or given.get("notebook_path") or "")
        targets = [(path, cwd)] if path else []
    elif tool in SHELLS:
        targets = shell_targets(str(given.get("command") or ""), cwd, "powershell" if tool == "PowerShell" else "bash")
    else:
        return
    allowed = {name.lower() for name in top["allowed"]}
    lanes = os.path.normcase(os.path.join(os.path.dirname(PRIMARY), "lanes")) if DISCOVERED else None
    named = re.compile(top["lanes"], re.I)
    for path, folder in targets:
        where = place(path, folder)
        checkout = max((root for root in (PRIMARY, ROOT) if inside_of(where, root)), key=len, default=None)
        if checkout is None and lanes and inside_of(where, lanes):
            lane = where[len(lanes) + 1:].split(os.sep)[0]
            if named.match(lane) and os.path.isdir(os.path.join(lanes, lane)): checkout = os.path.join(lanes, lane)
        if checkout is None or where == checkout: continue
        entry = where[len(checkout) + 1:].split(os.sep)[0]
        if entry.lower() not in allowed:
            deny(f"refused — «{path[:120]}» would be a new entry at the top of a checkout: {top['reason']}.")


TASK_RECORDS = ("bindings", "sessions", "active", "claims", "journal")   # under <work>/<pc>/.factory: written by the factory alone


def task_work_root():
    """The folder a PC's tasks live in, as identity.work_root reads it: FACTORY_PCS, else <clone>-work beside the primary checkout."""
    given = os.environ.get("FACTORY_PCS", "").strip()
    return os.path.normcase(os.path.abspath(given)) if given else PRIMARY.rstrip(os.sep) + "-work"


def factory_module(name):
    """A module of the kit's own factory package (<kit>/tools/factory), loaded from source like the rest of the guard."""
    import importlib
    tools = os.path.join(KIT_ROOT, "tools")
    if tools not in sys.path: sys.path.insert(0, tools)
    return importlib.import_module("factory." + name)


def task_write_targets(call):
    """What this call may write, as (path as given, full path): a Write, Edit or NotebookEdit path, or a shell line's targets (deep)."""
    tool, given = call.get("tool_name") or "", call.get("tool_input") or {}
    cwd = os.path.normcase(os.path.abspath(str(call.get("cwd") or os.getcwd())))
    if tool in WRITERS:
        path = str(given.get("file_path") or given.get("notebook_path") or "")
        found = [(path, cwd)] if path else []
    elif tool in SHELLS:
        shell = "powershell" if tool == "PowerShell" else "bash"
        found = shell_targets(str(given.get("command") or ""), cwd, shell, deep=True)
    else:
        return []
    return [(path, place(path, folder)) for path, folder in found]


def session_record_exists(work, session):
    """Whether any PC folder of the work folder holds this session's task record (factory.binding.active reads it)."""
    if not re.match(r"^[A-Za-z0-9_-]{1,128}$", session) or not os.path.isdir(work): return False
    return any(os.path.isfile(os.path.join(work, pc, ".factory", "active", session + ".json")) for pc in os.listdir(work))


def judge_task_write(call, path, where, pcd, item, active, binding_module):
    """A write inside <work>/<pc>/wt/<item>: judged by that task's binding alone, the factory's own write policy deciding it."""
    wt = os.path.join(pcd, "wt", item)
    if active is not None and str(active["item"]) != item:
        deny(f"refused — «{path[:120]}» is in task {item}'s worktree, and this session works on task {active['item']} "
             f"({active['worktree']}): one task per session. Finish it, or take task {item} with factory resume {item}.")
    try:
        b = binding_module.load(os.path.join(pcd, ".factory", "bindings", item + ".json"))
    except FileNotFoundError:
        deny(f"refused — «{path[:120]}»: {wt} is a task worktree with no binding, so nothing is written in it. Run factory start {item}.")
    if os.path.normcase(os.path.abspath(b["worktree"])) != wt:
        deny(f"refused — «{path[:120]}»: task {item}'s binding names another worktree ({b['worktree']}).")
    lost = binding_module.revoked(b)
    if lost:
        deny(f"refused — «{path[:120]}»: task {item}'s claim was lost ({lost}), so nothing more is written in its worktree.")
    policy = factory_module("policy")
    agent = (call.get("agent_type") or "?") if call.get("agent_id") else None
    profile, why = policy.profile_for(b, agent)
    if why:
        deny(f"refused — «{path[:120]}» in task {item}'s worktree: {why}; there only the task's coder writes, and the main session "
             f"its spec and report.")
    # The main session writes the task's spec (the spec-writer's folder) as well as what its host profile writes (item 31).
    profiles = [profile] + (["spec-writer"] if agent is None and "spec-writer" in policy.PROFILES else [])
    reasons = [policy._write_refusal(where, wt, policy.PROFILES[name], b) for name in profiles]
    if all(reasons):
        deny(f"refused — «{path[:120]}» in task {item}'s worktree: {reasons[0]} (its paths: {', '.join(b['paths']) or 'none'}).")


def check_task_write(call, rules):
    """Item 31 (the lead, 2026-12-13: «the session in front of the developer does the work»): the guard finds a write's task by the
    write's own path, never by the session's folder or environment.
    - A write inside <work>/<pc>/wt/<id>/ is judged by task <id>'s binding (<work>/<pc>/.factory/bindings/<id>.json): inside its paths
      and past its code gate, by the main session or the task's coder; refused when the binding is missing, names another worktree or
      was revoked, and when this session works on another task.
    - The task records under <work>/<pc>/.factory (bindings, sessions, active, claims, journal) are the factory's: no call writes them.
    - A session works on a task when its record <work>/<pc>/.factory/active/<session_id>.json names a task whose binding stands
      (`factory start` and `factory resume` write it; `factory finish` removes it). While it does, nothing in the clone is written.
    - A session with no such record keeps today's rules. A failure while judging a write that touches the work folder, or in a session
      with a record, refuses the call; any other failure is warned and let through (guarded)."""
    work = task_work_root()
    session = str(call.get("session_id") or "")
    held = session_record_exists(work, session)
    try:
        targets = task_write_targets(call)
    except Exception:
        if held: deny("refused — this session works on a task, and the files this call writes could not be read, so it is refused.")
        raise
    if not targets or (not held and not any(inside_of(where, work) for _, where in targets)): return
    try:
        binding_module = factory_module("binding")
        active = binding_module.active(work, session) if held else None
        for path, where in targets:
            if inside_of(where, work) and where != work:
                parts = where[len(work) + 1:].split(os.sep)
                if len(parts) >= 3 and parts[1] == "wt" and parts[2].isdigit():
                    judge_task_write(call, path, where, os.path.join(work, parts[0]), parts[2], active, binding_module)
                elif len(parts) >= 3 and parts[1] == ".factory" and parts[2] in TASK_RECORDS:
                    deny(f"refused — «{path[:120]}» is a task record of the factory's ({parts[2]}): only factory commands write it.")
            elif active is not None and inside_of(where, PRIMARY):
                deny(f"refused — «{path[:120]}»: this session works on task {active['item']}, whose files are written in its worktree "
                     f"{active['worktree']} by absolute path; the clone is not written while the task is open here (factory finish ends it).")
    except SystemExit:
        raise
    except Exception as error:
        deny(f"refused — the task guard could not judge this write ({type(error).__name__}: {str(error)[:120]}), so it is refused.")


def guarded(check, call, rules):
    """A defect inside one of the 2026-11-13 checks never blocks a session (the hook's onFailure is block): it warns and lets the call go."""
    global warning
    try:
        check(call, rules)
    except SystemExit:
        raise
    except Exception as error:
        warning = (warning + " " if warning else "") + f"command_guard: {check.__name__} failed ({type(error).__name__}); the call was let through."


# a command that runs git by a path the word split cannot read (quoted, with spaces, after PowerShell's «&») and pushes
SPELLED_GIT_PUSH = re.compile(r"""(?i)^\s*(?:&\s*)?["']?(?:[^"'\n]*[\\/])?git(?:\.exe)?["']?\s+(?:[^;&|\n]*\s)?push\b""")


def pushed_task_branch(command, block, cwd):
    """a work item (A10): the task branch a `git push` command sends — the one explicit form allowed on a developer's PC, `git push
    [-u|--set-upstream] [--porcelain] origin <b>` or `… origin refs/heads/<b>:refs/heads/<b>` with the same <b> on both sides — or None
    for any other push (an omitted refspec, HEAD, several refspecs, a tag, a deletion, --all, --mirror, --follow-tags, a branch that is not
    a task's, one that is not a local branch or that a tag shares, one whose recorded work item is not the id in its name, push.followTags
    true as git reads a boolean). The config is the
    checkout's the call runs in (<cwd>, the call's own folder), never the hook process's. False when the command is no push at all."""
    try: words = shlex.split(command)
    except ValueError: words = command.split()
    # git as Windows spells it too: «git.exe», or either by its full path
    if not words or os.path.basename(words[0].replace("\\", "/")).lower() not in ("git", "git.exe"):
        # a git push spelled any other way — a quoted path with spaces, PowerShell's call operator — is no explicit form: refused (verify r5)
        return None if SPELLED_GIT_PUSH.search(command) else False
    # «push» right after «git» is the one explicit form; a global option before it (-c <name>=<value>, --namespace <name>, --no-pager …)
    # takes a value or not, so the subcommand cannot be told from the words: any «push» among them is then read as a push, and refused
    if words[1:2] != ["push"]: return None if len(words) > 1 and words[1].startswith("-") and "push" in words[2:] else False
    after = words[2:]
    options = [w for w in after if w.startswith("-")]
    places = [w for w in after if not w.startswith("-")]
    if any(o not in block["push_options"] for o in options) or len(places) != 2 or places[0] != block["remote"]: return None
    head = "refs/heads/"
    if ":" in places[1]:
        source, _, destination = places[1].partition(":")
        if source != destination or not source.startswith(head): return None
        name = source[len(head):]
    else:
        name = places[1]
    shape = re.match(block["task_branch"], name)
    if not shape: return None
    try: return owned_task_branch(name, shape.group(2), head, cwd)
    except (OSError, subprocess.SubprocessError): return None   # git could not be asked: no decision, so the push is refused (verify r5)


def owned_task_branch(name, task_id, head, cwd):
    """<name> when the checkout at <cwd> holds it as a local branch no tag shares, records <task_id> as its work item, and sends no tag
    with a push; else None. A git call that cannot run raises, and pushed_task_branch refuses."""
    git = lambda *rest: subprocess.run(["git", *rest], capture_output=True, text=True, timeout=10, cwd=cwd)
    config = lambda *key: git("config", *key)
    # the name is a local branch and nothing else: a tag of the same name would be what the shorthand sends (A10)
    if git("show-ref", "--verify", "--quiet", head + name).returncode != 0: return None
    if git("show-ref", "--verify", "--quiet", "refs/tags/" + name).returncode == 0: return None
    # the value as git prints it, its one closing line break aside: a value padded with spaces is not the id
    if config("--get", "branch.%s.kitTask" % name).stdout.removesuffix("\n") != task_id: return None
    # push.followTags as git reads a boolean: unset (exit 1) or false alone let the push through — yes, on, 1, true and a valueless
    # entry (which the untyped read prints as nothing) are true, and a value git cannot read (exit 128) is not false either
    follow_tags = config("--type=bool", "--get", "push.followTags")
    if follow_tags.returncode != 1 and (follow_tags.returncode != 0 or follow_tags.stdout.strip() != "false"): return None
    return name


def call_folder(call):
    """The folder the call runs in: its own cwd, else the hook process's."""
    return str(call.get("cwd") or os.getcwd())


def team_block(call, rules):
    """The `team_push` rules when this session is a developer's (KIT_ROLE) and the call is a shell line; else None."""
    block = rules.get("team_push")
    if not block or os.environ.get(block["role_variable"], "").strip() != block["role"]: return None
    return block if (call.get("tool_name") or "") in SHELLS else None


def team_allows(call, rules, command):
    """Whether this command is a developer's push of their own task branch, which the main session's «every push is Haiku's» then lets through."""
    block = team_block(call, rules)
    try: return bool(block) and not re.search(block["push_elsewhere"], command) and bool(pushed_task_branch(command, block, call_folder(call)))
    except Exception: return False   # a defect here must not block the session: the push then meets the main session's own rule


def check_team_push(call, rules):
    """a work item (R15): on a developer's PC — KIT_ROLE=developer — a direct `git push` is refused unless it is their own task branch,
    any config that changes what a push sends and any git global option before the push are refused with it, as is a push run in another checkout than the call's own folder (a
    folder change before it on the line, `git -C`, `--git-dir`, `--work-tree`), and the lead's steps (the `factory` commands
    `lead_commands` lists: merge, release, sync, request, init, sprint-start and the gates) are refused. With KIT_ROLE unset or `lead` nothing changes."""
    block = team_block(call, rules)
    if not block: return
    line = str((call.get("tool_input") or {}).get("command") or "")
    # git in any case, as Windows runs it (GIT, Git.exe — a work item), and the config that changes what it sends read the same way
    if re.search(r"\bgit\b[^;&|\n]*\bpush\b", line, re.I) and (re.search(block["push_config"], line, re.I) or re.search(block["push_elsewhere"], line)):
        deny(f"refused — {block['push_reason']}.")
    for command in commands_of(line):
        if any(re.search(p, command) for p in block["lead_commands"]):
            deny(f"refused — «{command[:120]}»: {block['lead_reason']}.")
        pushed = pushed_task_branch(command, block, call_folder(call))
        if pushed is None:
            deny(f"refused — {block['push_reason']}.")


def check_main(call, rules):
    tool = call.get("tool_name") or ""
    for rule in rules["tool_rules"]:
        if re.search(rule["tools"], tool):
            deny(f"refused — {tool} is not the main session's: {rule['reason']}. Brief {rule['owner']} and read its report "
                 f"(CLAUDE.md «Workers»).")
    if tool not in SHELLS: return
    fallbacks = [re.compile(p) for p in rules["fallbacks"]["commands"]]
    for command in commands_of(str((call.get("tool_input") or {}).get("command") or "")):
        if any(f.search(command) for f in fallbacks) or team_allows(call, rules, command): continue
        for rule in rules["command_rules"]:
            if any(re.search(p, command, re.I) for p in rule["commands"]):
                deny(f"refused — «{command[:120]}» is not the main session's: {rule['reason']}. Brief {rule['owner']} with this "
                     f"command and read its report (CLAUDE.md «Workers»).")


try:
    call = json.loads(sys.stdin.buffer.read().decode("utf-8"))   # UTF-8 whatever the PC's code page
except ValueError:
    deny("the tool call could not be read, so it is refused (CLAUDE.md «Workers»).")
try:
    rules = json.load(open(RULES, encoding="utf-8"))
except (OSError, ValueError) as error:
    deny(f"its rules file {RULES} could not be read ({error.__class__.__name__}), so the call is refused.")
guarded(check_everyone, call, rules)
if call.get("tool_name") in READERS:   # Read and Grep come here for the secret files alone: no token check, no other rule
    if warning: print(json.dumps(spoken()))
    sys.exit(0)
guarded(check_top_level, call, rules)
guarded(check_task_write, call, rules)
guarded(check_team_push, call, rules)
check_token(call, rules["token_refused"])
if call.get("agent_id") and call.get("tool_name") in WRITERS:
    guarded(check_worker_write, call, rules)
if call.get("tool_name") == "Agent":
    check_agent(call.get("tool_input") or {}, rules)
elif not call.get("agent_id"):
    check_main(call, rules)
if asking: decide("ask", asking)
if warning: print(json.dumps(spoken()))
sys.exit(0)
