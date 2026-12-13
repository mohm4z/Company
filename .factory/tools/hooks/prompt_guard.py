#!/usr/bin/env python3
"""Prompt guard: stops a prompt that names a blocked word before Claude Code sends it.

Who runs it
    Claude Code, on the developer's PC, before every prompt typed in this repository is sent: the
    UserPromptSubmit hook in .claude/settings.json. It is a hook of its own, sharing no file with any other.

What it does
    1. Reads what Claude Code hands it on standard input: JSON with the prompt ("prompt") and the folder the
       session works in ("cwd"). Pasted text arrives inside the prompt, so it is checked too.
    2. Looks for every entry of blocked-words.txt (beside this file) in the prompt's text, after taking out what the
       list's exceptions (its lines starting with !) match.
    3. Looks for the same entries inside every file the prompt names with @, and in the names of every folder it
       names with @ - read here, on the PC, from the session's folder and from the project's root. A network path
       (\\\\server\\share) is refused without being opened.
    4. Answers with its exit code:
         0  nothing found: Claude Code sends the prompt.
         2  a blocked word was found, or the check could not be finished: Claude Code does not send the prompt,
            and shows the message this script writes to standard error to the developer only.

What it never does
    It writes no file and opens no network connection of its own: it imports only json, os, re, sys, unicodedata
    and pathlib from Python's standard library, and test_prompt_guard.py fails if anything else is imported.
    It fails closed: any error stops the prompt rather than letting it through unchecked.

a work item (the lead, 2026-11-24).
"""
import json
import os
import re
import sys
import unicodedata
from pathlib import Path

# The project's list: the lead fills it from blocked-words.example.txt in the project setup and commits it; every PC gets it
# with the clone and each pull.
WORDS_FILE = Path(os.environ.get("KIT_BLOCKED_WORDS") or Path(__file__).resolve().parents[2] / "tools" / "guards" / "blocked-words.txt")
# A line of the list that starts with this mark is an exception: what it matches is never read as a blocked word.
EXCEPTION_MARK = "!"

# Claude Code reads exit code 2 from a UserPromptSubmit hook as "do not send this prompt".
EXIT_SEND = 0
EXIT_STOP = 2

# An @-file larger than this is refused rather than sent half-checked.
MAX_FILE_BYTES = 10 * 1024 * 1024
# A folder named with @ whose entries are more than this is refused rather than sent half-checked.
MAX_FOLDER_ENTRIES = 10_000
# Files whose words a plain-text reader cannot see (pictures, PDF, Office, archives) are refused: their text is unknown.
UNREADABLE_SUFFIXES = frozenset({
    ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".ico", ".heic", ".svgz",
    ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".rtf",
    ".zip", ".7z", ".rar", ".gz", ".tar",
})


# --- One spelling for what a reader sees as the same word ------------------------------------------------------

_SHADDA = "\u0651"

# Letters NFKD leaves apart from the form the list uses, and tatweel, which only stretches a letter.
_SAME_LETTER = str.maketrans({
    "ٱ": "ا",  # alef wasla
    "ى": "ي",  # alef maqsura
    "ک": "ك",  # Persian kaf
    "ی": "ي",  # Persian yeh
    "ـ": None,  # tatweel
})
# Kept until the exceptions are taken out, because a shadda or a teh marbuta can be all that tells one apart from a
# blocked word; then the shadda goes and ة becomes ه, as the entries are compared.
_AFTER_EXCEPTIONS = str.maketrans({_SHADDA: None, "ة": "ه"})

# Code names are split into words, so a blocked English word is found inside them.
_CODE_NAME_SPLITS = (
    re.compile(r"([a-z])([A-Z])"),         # orderCode → order Code
    re.compile(r"([A-Z]+)([A-Z][a-z])"),   # APIClient → API Client
    re.compile(r"([A-Za-z])([0-9])"),      # code2 → code 2
    re.compile(r"([0-9])([A-Za-z])"),      # 2fa → 2 fa
)

# Every kind of line break Python's splitlines knows becomes one "\n", so line numbers match the developer's editor.
_LINE_BREAK = re.compile("\r\n|[\r\n\v\f\x1c\x1d\x1e\x85\u2028\u2029]")
_SPACES = re.compile(r"[^\S\n]+")
_SPACE_BY_BREAK = re.compile(r" ?\n ?")
# «و» typed apart from the word it joins (و الدخل) is joined back, as the list writes it.
_WAW_APART = re.compile(r"(?<![^ \n])و (?=[\u0600-\u06FF])")


def _prepare(text):
    """The text with one spelling for what a reader sees as the same, the shadda and ة still kept.

    NFKD separates every letter from its marks (أ → ا + hamza, é → e + accent) and turns Arabic presentation forms and
    full-width letters into plain ones; the marks (category Mn: harakat, hamza) but the shadda, and the invisible
    characters (category Cf: zero-width joiners, direction marks), are then dropped, so neither can hide a word. Then
    ٱ ى ک ی take the list's form, tatweel goes, code names are split into words, everything is lower case, every run of
    spaces and tabs becomes one space, and a «و» typed apart is joined to its word. Plain ASCII text skips the Unicode
    steps, which change nothing in it, so a large code file is checked quickly.
    """
    if not text.isascii():
        decomposed = unicodedata.normalize("NFKD", text)
        text = "".join(c for c in decomposed if c == _SHADDA or unicodedata.category(c) not in ("Mn", "Cf"))
        text = text.translate(_SAME_LETTER)
    for split in _CODE_NAME_SPLITS:
        text = split.sub(r"\1 \2", text)
    text = _LINE_BREAK.sub("\n", text.casefold())
    text = _SPACE_BY_BREAK.sub("\n", _SPACES.sub(" ", text)).strip(" ")
    return _WAW_APART.sub("و", text)


def normalise(text, exceptions=()):
    """The text as the guard compares it; each line of the text stays one line.

    Every match of an exception becomes a space, so what it covers is never read as a blocked word; then the shadda
    goes and ة becomes ه.
    """
    text = _prepare(text)
    for exception in exceptions:
        text = exception.sub(" ", text)
    return text if text.isascii() else text.translate(_AFTER_EXCEPTIONS)


_ARABIC_LETTER = re.compile("[\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF]")


class BlockedWord:
    """One entry of the list, ready to be looked for in normalised text."""

    def __init__(self, written, line=None):
        self.written = written
        self.line = line                 # where the list writes it, counted from 1
        # The entry as the guard compares it: two entries with one key are one word to the guard.
        self.key = key = normalise(written)
        if not key:
            raise ValueError(f"an entry of {WORDS_FILE.name} is empty once normalised: {written!r}")
        # The words of an entry may stand on one line or across a line break.
        body = "[ \n]+".join(re.escape(part) for part in key.split())
        if _ARABIC_LETTER.search(key):
            # Arabic: anywhere inside the text, so a prefix (ال، و، ب) or a suffix (ية، ات) is caught too.
            self.pattern = re.compile(body)
        else:
            # English: a whole word, so a longer English word that only contains it is not caught.
            self.pattern = re.compile(r"(?<![a-z0-9])" + body + r"(?![a-z0-9])")


class WordList:
    """The list's blocked words, and its exceptions as written and as patterns over prepared text."""

    def __init__(self, words, exceptions):
        self.words = words
        self.exceptions = exceptions
        self.exception_patterns = []
        for written in exceptions:
            key = _prepare(written)
            if not key:
                raise ValueError(f"an exception of {WORDS_FILE.name} is empty once normalised: {written!r}")
            self.exception_patterns.append(re.compile(re.escape(key)))


def parse_word_list(text):
    """Every entry of a list's text, a list with no blocked word included: comments (#) and blank lines are skipped, and a
    line starting with ! is an exception."""
    words, exceptions = [], []
    for number, line in enumerate(text.splitlines(), 1):
        entry = line.strip()
        if not entry or entry.startswith("#"):
            continue
        if entry.startswith(EXCEPTION_MARK):
            exceptions.append(entry[len(EXCEPTION_MARK):].strip())
        else:
            words.append(BlockedWord(entry, number))
    return WordList(words, exceptions)


def load_word_list(path=WORDS_FILE):
    """Every entry of the list; a list with no blocked word is an error, so an emptied list stops every prompt."""
    word_list = parse_word_list(path.read_text(encoding="utf-8-sig"))
    if not word_list.words:
        raise ValueError(f"{path.name} lists no word")
    return word_list


def words_in(text, word_list):
    """Each blocked word found in the text, with the line (counted from 1) where it first starts."""
    whole = normalise(text, word_list.exception_patterns)
    found = []
    for word in word_list.words:
        match = word.pattern.search(whole)
        if match:
            found.append((word.written, whole.count("\n", 0, match.start()) + 1))
    return found


# --- Files and folders the prompt names with @ ---------------------------------------------------------------

# @path, or @"a path with spaces"; an e-mail address (name@host) is not a mention.
_MENTION = re.compile(r'(?<![\w@])@(?:"([^"]+)"|([^\s"\'<>|]+))')
# A place inside the file after its name names the same file: @file.cs#L10-20, @file.cs:12, @file.cs:12:3.
_PLACE_IN_FILE = re.compile(r"(?:#L?\d+(?:-\d+)?|:\d+(?::\d+)?)$")
_TRAILING_PUNCTUATION = ".,;:!?)]}»،؛'`’”\""


def mentioned_names(prompt):
    """For each @ mention, every name it may mean, so the file is found whatever follows its name.

    The name as written, without invisible characters, and each shorter form left by taking off, one at a time, a
    trailing punctuation mark or a place in the file: «@file(1)» yields file(1), file(1 and file.
    """
    for quoted, bare in _MENTION.findall(prompt):
        written = quoted or bare
        names = []
        for name in (written, "".join(c for c in written if unicodedata.category(c) != "Cf")):
            while name and name not in names:
                names.append(name)
                shorter = _PLACE_IN_FILE.sub("", name)
                name = shorter if shorter != name else name[:-1] if name[-1] in _TRAILING_PUNCTUATION else name
        yield written, names


def _is_network_path(text):
    # \\server\share, //server/share and the \\?\ and \\.\ device forms: opening one can reach another machine.
    return text.startswith(("\\\\", "//"))


def check_mention(written, names, bases, word_list):
    """The reasons not to send what one @ mention names; nothing when it is no file or folder on this PC."""
    reasons, seen = [], set()
    for name in names:
        expanded = os.path.expanduser(name)
        if _is_network_path(expanded):
            return [f"• «{written}»: مسار شبكة لا يفتحه الحارس، فلا تُرسل الرسالة"]
        candidates = [expanded] if os.path.isabs(expanded) else [os.path.join(base, expanded) for base in bases]
        for candidate in candidates:
            if _is_network_path(candidate):
                return [f"• «{written}»: مسار شبكة لا يفتحه الحارس، فلا تُرسل الرسالة"]
            key = os.path.normcase(os.path.abspath(candidate))
            if key in seen:
                continue
            seen.add(key)
            try:
                if os.path.isdir(candidate):
                    reasons += _check_folder(candidate, name, word_list)
                elif os.path.isfile(candidate):
                    reasons += _check_file(Path(candidate), name, word_list)
            except OSError as error:
                reasons.append(f"• «{name}»: تعذّرت قراءته ({error.strerror or type(error).__name__})، فلا تُرسل الرسالة")
    # A name that is no file or folder here (a person, an agent, a resource of another tool) has nothing to read.
    return reasons


def _check_file(path, shown, word_list):
    if path.suffix.casefold() in UNREADABLE_SUFFIXES:
        return [f"• الملف «{shown}»: لا يقرأ الحارس ما بداخله (صورة أو PDF أو Office أو أرشيف)، فلا تُرسل الرسالة"]
    if path.stat().st_size > MAX_FILE_BYTES:
        return [f"• الملف «{shown}»: أكبر من {MAX_FILE_BYTES // (1024 * 1024)} MB فلا يفحصه الحارس، فلا تُرسل الرسالة"]
    text = _as_text(path.read_bytes())
    if text is None:
        return [f"• الملف «{shown}»: ملف ثنائي لا يقرأ الحارس ما بداخله، فلا تُرسل الرسالة"]
    return [_found_line(word, line, f"الملف «{shown}»") for word, line in words_in(text, word_list)]


# A byte-order mark names the encoding; UTF-32's are tried first, because UTF-16's are their first two bytes.
_BYTE_ORDER_MARKS = (
    (b"\xff\xfe\x00\x00", "utf-32"), (b"\x00\x00\xfe\xff", "utf-32"),
    (b"\xff\xfe", "utf-16"), (b"\xfe\xff", "utf-16"),
)


def _as_text(data):
    """The file's text, or None when it is binary."""
    for mark, encoding in _BYTE_ORDER_MARKS:
        if data.startswith(mark):
            return data.decode(encoding, errors="replace")
    if b"\x00" in data[:8192]:
        return None
    try:
        return data.decode("utf-8-sig")
    except UnicodeDecodeError:
        # An Arabic Windows file (code page 1256): every byte decodes, so no word is skipped.
        return data.decode("cp1256", errors="replace")


def _check_folder(path, shown, word_list):
    # Claude Code sends a folder named with @ as a listing of its entries, so the names are what is checked.
    names = []
    with os.scandir(path) as entries:
        for entry in entries:
            names.append(entry.name)
            if len(names) > MAX_FOLDER_ENTRIES:
                return [f"• المجلد «{shown}»: فيه أكثر من {MAX_FOLDER_ENTRIES} عنصر فلا يفحصه الحارس، فلا تُرسل الرسالة"]
    found = words_in("\n".join(names), word_list)
    return [_found_line(word, None, f"أسماء ما في المجلد «{shown}»") for word, _ in found]


# --- The answer to Claude Code ---------------------------------------------------------------------------------

class Found(str):
    """A reason that is a blocked word found: the one kind of reason a rephrased prompt fixes."""


def _found_line(word, line, place):
    return Found(f"• «{word}» في {place}" + (f"، السطر {line}" if line else ""))


def check_prompt(prompt, cwd, word_list):
    """Every reason not to send the prompt, one line each; an empty list means it may be sent."""
    # A mention is looked for from the session's folder and from the project's root, which Claude Code names.
    bases = list(dict.fromkeys(base for base in (cwd, os.environ.get("CLAUDE_PROJECT_DIR")) if base))
    reasons = [_found_line(word, line, "نص الرسالة") for word, line in words_in(prompt, word_list)]
    for written, names in mentioned_names(prompt):
        reasons += check_mention(written, names, bases, word_list)
    return list(dict.fromkeys(reasons))


REPHRASE = "أعد صياغتها بلا هذه الكلمات، ثم أرسلها."
DROP_MENTION = "احذف الإشارة (@) إلى ما لم يفحصه الحارس، أو انسخ منه في الرسالة النص الذي تحتاجه، ثم أرسلها."
SEND_AGAIN = "أرسلها مرة أخرى؛ إن تكرّر هذا فأخبر قائد الفريق بهذه الرسالة."


class ListProblem(Exception):
    """The blocked-words list cannot be used: the lead's project setup or the PC's setup fixes it, never a rephrased prompt."""


def setup_command():
    """The one command that sets this clone's PC up, its path as Windows writes it (Git Bash's /c/… becomes c:\\…)."""
    project = os.environ.get("CLAUDE_PROJECT_DIR") or str(Path(__file__).resolve().parents[3])
    m = re.match(r"^/([a-zA-Z])/(.*)$", project)
    if m:
        project = m.group(1) + ":\\" + m.group(2).replace("/", "\\")
    return 'powershell -ExecutionPolicy Bypass -File "%s"' % (Path(project) / ".factory" / "tools" / "dev-pc" / "setup.ps1")


SETUP_NOTICE = ("⚠ قائمة الكلمات المحظورة ليست في المشروع بعد: الرسائل لا تُفحص حتى يضيفها قائد الفريق في تجهيز المشروع "
                "وتصل مع git pull. — ⚠ The project has no blocked-words list yet: messages are not checked until the lead "
                "adds it in the project setup and it arrives with git pull.")
SETUP_CONTEXT = ("The project's blocked-words list is not in this clone yet (missing, or listing no word), so this message was "
                 "not checked for blocked words (an accepted risk, FACTORY.md «Accepted risk: unchecked prompts while a PC is "
                 "not set up»). The list is the project's: the lead adds its words in the project setup (the project-setup "
                 "skill, factory init) and commits it, and each PC gets it with git pull. It is never a developer's step: "
                 "never create, open or fill it on this PC, and never ask anyone for a blocked word in the chat. If this is the "
                 "lead setting the project up, the project-setup skill's step adds it; otherwise say once that messages are "
                 "unchecked until the lead's project setup, and go on with the message.")


class NotSetUp(Exception):
    """The list is missing or lists no word: the project's setup has not added it yet, and the prompt goes through with a
    notice."""


def in_setup_mode(path=WORDS_FILE):
    """True until the project's list holds a word: no list, or a readable list with no word. A broken list is no such
    state."""
    if not path.exists():
        return True
    try:
        text = path.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeDecodeError):
        return False                       # unreadable or broken: fail closed, never a pass
    entries = [l.strip() for l in text.splitlines()]
    return not any(e and not e.startswith("#") and not e.startswith(EXCEPTION_MARK) for e in entries)


def let_through_for_setup():
    """Setup mode's answer: the prompt goes on, the developer sees the notice, Claude is told to start the setup."""
    answer = {"systemMessage": SETUP_NOTICE,
              "hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": SETUP_CONTEXT}}
    sys.stdout.buffer.write(json.dumps(answer, ensure_ascii=False).encode("utf-8"))
    sys.stdout.flush()
    return EXIT_SEND


def read_word_list(path=WORDS_FILE):
    """load_word_list, each way the list can fail named with its own fix (ListProblem), never as an error to rephrase;
    NotSetUp when the PC is in setup mode."""
    if in_setup_mode(path):
        raise NotSetUp()
    try:
        return load_word_list(path)
    except FileNotFoundError:
        raise ListProblem(f"• قائمة الكلمات المحظورة ليست في المشروع بعد ({path.name} غير موجود): يضيفها قائد الفريق في تجهيز المشروع")
    except UnicodeDecodeError:
        raise ListProblem(f"• ملف القائمة {path.name} ليس بترميز UTF-8: احفظه في Notepad بترميز UTF-8")
    except OSError as error:
        raise ListProblem(f"• تعذّرت قراءة قائمة الكلمات المحظورة {path.name} ({error.strerror or type(error).__name__})")
    except ValueError as error:
        if "lists no word" in str(error):
            raise ListProblem(f"• القائمة {path.name} لا تحوي أي كلمة: يضيفها قائد الفريق في تجهيز المشروع")
        raise ListProblem(f"• في القائمة {path.name} استثناء (سطر يبدأ بـ !) فارغ بعد التطبيع: صحّحه أو احذفه")


def setup_steps():
    command = setup_command()
    return [f"شغّل هذا الأمر في PowerShell: {command}", "ثم افتح Claude من جديد وقل: ابدأ التجهيز",
            f"Run in PowerShell: {command} — then open Claude again and say: ابدأ التجهيز (start the setup)"]


def closing_for(reasons):
    """What to do next: rephrase only when a blocked word was found; drop the @ mention of what was not read."""
    lines = []
    if any(isinstance(r, Found) for r in reasons):
        lines.append(REPHRASE)
    if any(not isinstance(r, Found) for r in reasons):
        lines.append(DROP_MENTION)
    return lines


def refuse(reasons, closing=None):
    message = "\n".join([
        "لم تُرسل الرسالة: أوقفها حارس الكلمات المحظورة.",
        "Prompt not sent: stopped by the prompt guard (tools/prompt-guard).",
        "",
        *reasons,
        "",
        *(closing if closing is not None else closing_for(reasons)),
    ])
    try:
        sys.stderr.buffer.write((message + "\n").encode("utf-8"))
        sys.stderr.flush()
    except Exception:  # a closed or broken standard error: the developer misses the reason, the prompt still stops
        pass
    return EXIT_STOP


def main():
    try:
        raw = sys.stdin.buffer.read()       # read first: the caller never meets a closed pipe, whatever stops the prompt
    except Exception as error:
        return refuse([f"• تعذّر على الحارس إكمال الفحص ({type(error).__name__})"], [SEND_AGAIN])
    try:
        word_list = read_word_list()
    except NotSetUp:                # setup mode: the lead's accepted risk, said on screen
        return let_through_for_setup()
    except ListProblem as problem:  # fail closed, and say how to set the list up
        return refuse([str(problem)], setup_steps())
    except Exception as error:
        return refuse([f"• تعذّر على الحارس قراءة قائمة الكلمات المحظورة ({type(error).__name__})"], setup_steps())
    try:
        request = json.loads(raw.decode("utf-8"))
        prompt = request["prompt"]
        if not isinstance(prompt, str):
            raise TypeError("the prompt is not text")
        reasons = check_prompt(prompt, request.get("cwd") or os.getcwd(), word_list)
    except Exception as error:  # fail closed: a check that did not finish never lets a prompt out
        return refuse([f"• تعذّر على الحارس إكمال الفحص ({type(error).__name__})"], [SEND_AGAIN])
    return refuse(reasons) if reasons else EXIT_SEND


if __name__ == "__main__":
    try:
        code = main()
    except BaseException:  # nothing that goes wrong may end in an exit code Claude Code reads as "send"
        code = EXIT_STOP
    sys.exit(code)
