#!/usr/bin/env python3
"""Tests of the prompt guard, run exactly as Claude Code runs it: a separate process, the prompt on standard input.

    python -I tools/prompt-guard/test_prompt_guard.py

Every blocked prompt below is built from blocked-words.txt itself, so this file spells no blocked word of its own.
a work item (the lead, 2026-11-24).
"""
import ast
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
KIT = HERE.parents[1]
GUARD = KIT / "tools" / "hooks" / "prompt_guard.py"
os.environ.setdefault("KIT_BLOCKED_WORDS", str(KIT / "tools" / "guards" / "blocked-words.example.txt"))

_spec = importlib.util.spec_from_file_location("prompt_guard", GUARD)
prompt_guard = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(prompt_guard)

WORD_LIST = prompt_guard.load_word_list()
WORDS = [word.written for word in WORD_LIST.words]
EXCEPTIONS = WORD_LIST.exceptions
SHADDA = "ّ"
ARABIC = [w for w in WORDS if prompt_guard._ARABIC_LETTER.search(w)]
ENGLISH = [w for w in WORDS if w not in ARABIC]
ARABIC_ONE_WORD = next(w for w in ARABIC if " " not in w and len(w) >= 4)
ARABIC_PHRASE = next(w for w in ARABIC if " " in w)
ARABIC_WITH_ALEF = next(w for w in ARABIC if "ا" in w)
ENGLISH_ONE_WORD = ENGLISH[0]


def run_guard(request, guard=GUARD, project=None, timeout=30):
    """The guard's exit code and the message it shows the developer; (None, …) when it did not answer in time.

    Claude Code tells the hook the project's root in CLAUDE_PROJECT_DIR; here it is the request's own folder unless a test
    names another, so no test depends on the real repository's files.
    """
    payload = request if isinstance(request, bytes) else json.dumps(request).encode("utf-8")
    env = dict(os.environ)
    env["CLAUDE_PROJECT_DIR"] = project or (request.get("cwd") if isinstance(request, dict) else None) or str(HERE)
    try:
        done = subprocess.run([sys.executable, "-I", str(guard)], input=payload, capture_output=True, timeout=timeout, env=env)
    except subprocess.TimeoutExpired:
        return None, f"no answer within {timeout} s"
    return done.returncode, done.stderr.decode("utf-8")


class TheGuardOpensNothing(unittest.TestCase):
    def test_it_imports_only_local_standard_modules(self):
        allowed = {"json", "os", "re", "sys", "unicodedata", "pathlib"}
        imported = set()
        for node in ast.walk(ast.parse(GUARD.read_text(encoding="utf-8"))):
            if isinstance(node, ast.Import):
                imported |= {alias.name.split(".")[0] for alias in node.names}
            elif isinstance(node, ast.ImportFrom):
                imported.add(node.module.split(".")[0])
            elif isinstance(node, ast.Call) and getattr(node.func, "id", "") in ("__import__", "exec", "eval"):
                self.fail(f"the guard calls {node.func.id}, which could load anything")
        self.assertEqual(imported, allowed)


class APromptWithABlockedWordIsNotSent(unittest.TestCase):
    def assert_stopped(self, prompt, cwd=None):
        code, message = run_guard({"prompt": prompt, "cwd": cwd or str(HERE)})
        self.assertEqual(code, 2, f"sent: {prompt!r}")
        self.assertIn("لم تُرسل الرسالة", message)
        return message

    def test_every_listed_word_stops_the_prompt(self):
        for word in WORDS:
            with self.subTest(word=word):
                message = self.assert_stopped(f"please look at {word} today")
                self.assertIn(f"«{word}»", message)

    def test_the_message_names_the_line(self):
        message = self.assert_stopped(f"first line\nsecond line\nthird {ENGLISH_ONE_WORD} line")
        self.assertIn("السطر 3", message)

    def test_an_arabic_word_with_a_prefix_and_a_suffix(self):
        self.assert_stopped(f"راجع وال{ARABIC_ONE_WORD}ية اليوم")

    def test_an_arabic_word_with_harakat_tatweel_and_an_invisible_joiner(self):
        letters = list(ARABIC_ONE_WORD)
        disguised = letters[0] + "َ" + letters[1] + "ـ" + letters[2] + "‍" + "".join(letters[3:])
        self.assert_stopped(f"راجع {disguised}")

    def test_an_arabic_word_written_with_a_hamza_on_its_alef(self):
        self.assert_stopped(f"راجع {ARABIC_WITH_ALEF.replace('ا', 'أ', 1)}")

    def test_an_arabic_phrase_across_spaces_and_a_line_break(self):
        self.assert_stopped(ARABIC_PHRASE.replace(" ", "  \n "))

    def test_an_arabic_phrase_with_its_waw_written_apart(self):
        # A phrase no shorter entry already catches, so only the phrase itself can stop the prompt.
        def holds_another(w):
            return any(o != w and prompt_guard.normalise(o) in prompt_guard.normalise(w) for o in WORDS)
        phrase = next(w for w in ARABIC if " و" in w and not holds_another(w))
        message = self.assert_stopped(f"راجع {phrase.replace(' و', ' و ')}")
        self.assertIn(f"«{phrase}»", message)

    def test_an_english_word_in_any_case_and_inside_code_names(self):
        capitalised = ENGLISH_ONE_WORD.capitalize()
        for written in (ENGLISH_ONE_WORD.upper(), f"{capitalised}Office", f"get{capitalised}Rate",
                        f"{ENGLISH_ONE_WORD}_rate", f"{ENGLISH_ONE_WORD.upper()}Api", f"{ENGLISH_ONE_WORD}2"):
            with self.subTest(written=written):
                self.assert_stopped(f"rename {written}")


class AFileNamedWithAtIsReadOnThisPC(unittest.TestCase):
    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder, ignore_errors=True)

    def guard(self, prompt):
        return run_guard({"prompt": prompt, "cwd": str(self.folder)})

    def test_a_file_holding_a_word_stops_the_prompt_and_is_named(self):
        (self.folder / "notes.md").write_text(f"line one\n{ARABIC_ONE_WORD} here\n", encoding="utf-8")
        code, message = self.guard("summarise @notes.md please")
        self.assertEqual(code, 2)
        self.assertIn("«notes.md»", message)
        self.assertIn("السطر 2", message)

    def test_a_clean_file_is_sent(self):
        (self.folder / "notes.md").write_text("العملاء والموردون\n", encoding="utf-8")
        self.assertEqual(self.guard("summarise @notes.md")[0], 0)

    def test_a_quoted_path_with_spaces_and_a_line_range(self):
        (self.folder / "my notes.txt").write_text(ENGLISH_ONE_WORD, encoding="utf-8")
        self.assertEqual(self.guard('read @"my notes.txt"')[0], 2)
        (self.folder / "code.cs").write_text(f"// {ENGLISH_ONE_WORD}\n", encoding="utf-8")
        self.assertEqual(self.guard("read @code.cs#L1-2")[0], 2)

    def test_an_arabic_windows_file_and_a_utf16_file(self):
        (self.folder / "old.txt").write_bytes(f"نص {ARABIC_ONE_WORD}".encode("cp1256"))
        self.assertEqual(self.guard("read @old.txt")[0], 2)
        (self.folder / "wide.txt").write_bytes(f"text {ENGLISH_ONE_WORD}".encode("utf-16"))
        self.assertEqual(self.guard("read @wide.txt")[0], 2)

    def test_a_picture_pdf_or_binary_file_is_not_sent_because_its_text_is_unknown(self):
        (self.folder / "shot.png").write_bytes(b"\x89PNG\r\n\x1a\n")
        (self.folder / "spec.pdf").write_bytes(b"%PDF-1.7\n")
        (self.folder / "blob").write_bytes(b"MZ\x00\x01\x02")
        for name in ("shot.png", "spec.pdf", "blob"):
            with self.subTest(name=name):
                self.assertEqual(self.guard(f"look at @{name}")[0], 2)

    def test_a_folder_whose_entry_names_hold_a_word(self):
        (self.folder / "docs").mkdir()
        (self.folder / "docs" / f"{ARABIC_ONE_WORD}.md").write_text("x", encoding="utf-8")
        self.assertEqual(self.guard("list @docs/")[0], 2)

    def test_a_utf32_file(self):
        (self.folder / "wide32.txt").write_bytes(f"text {ENGLISH_ONE_WORD}".encode("utf-32"))
        self.assertEqual(self.guard("read @wide32.txt")[0], 2)

    def test_the_file_is_found_whatever_follows_its_name(self):
        for name in ("file(1)", "bad.md"):
            (self.folder / name).write_text(ENGLISH_ONE_WORD, encoding="utf-8")
        for prompt in ("read @file(1)", "read @bad.md:2", "read @bad.md​ now", "read @bad.md’"):
            with self.subTest(prompt=prompt):
                self.assertEqual(self.guard(prompt)[0], 2)

    def test_a_path_written_from_the_project_root_while_the_session_is_in_a_subfolder(self):
        (self.folder / "bad.md").write_text(ENGLISH_ONE_WORD, encoding="utf-8")
        (self.folder / "sub").mkdir()
        request = {"prompt": "read @bad.md", "cwd": str(self.folder / "sub")}
        self.assertEqual(run_guard(request, project=str(self.folder))[0], 2)

    def test_a_network_path_is_refused_without_being_opened(self):
        # 10.255.255.1 answers nothing: opening it would hang far past the hook's 15 s.
        code, message = run_guard({"prompt": r"read @\\10.255.255.1\share\x.txt", "cwd": str(self.folder)}, timeout=10)
        self.assertEqual(code, 2, message)
        self.assertIn("مسار شبكة", message)

    def test_a_mention_that_is_no_file_here_and_an_email_address_are_sent(self):
        self.assertEqual(self.guard("ask @reviewer and write to someone@example.com")[0], 0)


class TheExecutorMeaningIsSent(unittest.TestCase):
    """the lead, 2026-11-24: a word with a blocked word's letters that names the one who carries out the work is sent
    when its shadda is written or its form can mean nothing else - the list's lines that start with «!»."""

    def guard(self, prompt, cwd=HERE):
        return run_guard({"prompt": prompt, "cwd": str(cwd)})

    def test_the_list_has_exceptions_and_each_holds_a_blocked_word(self):
        self.assertTrue(EXCEPTIONS)
        for exception in EXCEPTIONS:
            with self.subTest(exception=exception):
                whole = prompt_guard.normalise(exception)
                self.assertTrue(any(word.pattern.search(whole) for word in WORD_LIST.words))

    def test_each_exception_is_sent_with_a_prefix_and_harakat(self):
        for exception in EXCEPTIONS:
            with_damma = exception[:1] + "ُ" + exception[1:]
            for written in (exception, "ال" + exception, "وال" + exception, "ال" + with_damma):
                with self.subTest(written=written):
                    self.assertEqual(self.guard(f"راجع {written} اليوم")[0], 0)

    def test_without_what_sets_it_apart_it_is_stopped(self):
        # The same letters with no shadda, or with ه for ة, may mean the blocked word, so they stay blocked.
        no_shadda = [e.replace(SHADDA, "") for e in EXCEPTIONS if SHADDA in e]
        with_heh = [e[:-1] + "ه" for e in EXCEPTIONS if e.endswith("ة")]
        self.assertTrue(no_shadda and with_heh)
        for written in no_shadda + with_heh:
            with self.subTest(written=written):
                self.assertEqual(self.guard(f"راجع {written} اليوم")[0], 2)

    def test_an_exception_does_not_hide_a_blocked_word_beside_it(self):
        self.assertEqual(self.guard(f"{EXCEPTIONS[0]} ثم {ARABIC_ONE_WORD}")[0], 2)

    def test_an_exception_inside_a_file_named_with_at(self):
        folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        (folder / "plan.md").write_text("\n".join(EXCEPTIONS), encoding="utf-8")
        self.assertEqual(self.guard("read @plan.md", folder)[0], 0)


class OrdinaryPromptsAreSent(unittest.TestCase):
    def test_ordinary_work_prompts(self):
        for prompt in (
            "ارفع بيانات العملاء إلى النظام القديم",
            "أضف عمودًا للموردين في الشاشة",
            "Run the API on port 5310 and the client on port 5173",
            "Add a customSettings flag and send the report to support",
            "",
        ):
            with self.subTest(prompt=prompt):
                self.assertEqual(run_guard({"prompt": prompt, "cwd": str(HERE)})[0], 0)

    def test_an_english_word_inside_a_longer_lower_case_word_is_not_caught(self):
        # A whole-word match, by design: written as one lower-case word with another, the English entry is missed.
        self.assertEqual(run_guard({"prompt": f"x{ENGLISH_ONE_WORD}x", "cwd": str(HERE)})[0], 0)


class TheGuardFailsClosed(unittest.TestCase):
    def test_input_that_is_not_json_or_has_no_prompt_stops_it(self):
        for request in (b"not json", {"cwd": "."}, {"prompt": 42}, [1, 2]):
            with self.subTest(request=request):
                code, message = run_guard(request)
                self.assertEqual(code, 2)
                self.assertIn("تعذّر على الحارس إكمال الفحص", message)

    def test_it_still_answers_stop_when_its_message_cannot_be_written(self):
        original = sys.stderr
        try:
            sys.stderr = None  # what Python gives a process whose standard error is closed
            self.assertEqual(prompt_guard.refuse(["x"]), 2)
        finally:
            sys.stderr = original

    def test_a_project_with_no_list_yet_lets_the_prompt_through_with_a_notice_until_the_list_has_a_word(self):
        # the lead's ruling: no list (or a list with no word) is setup mode; the risk «unchecked prompts while a PC is not
        # set up» is accepted and said on screen with every prompt. Item 29: the list is the project's, filled by the lead in
        # the project setup, so the notice says so and never asks for words on this PC
        folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        listed = folder / "blocked-words.txt"
        os.environ["KIT_BLOCKED_WORDS"], saved = str(listed), os.environ["KIT_BLOCKED_WORDS"]
        self.addCleanup(os.environ.__setitem__, "KIT_BLOCKED_WORDS", saved)
        word = ENGLISH_ONE_WORD
        for case, make in (("no list", lambda: None),
                           ("notes only", lambda: listed.write_text("# notes only\n\n", encoding="utf-8")),
                           ("exceptions only", lambda: listed.write_text("!something\n", encoding="utf-8"))):
            with self.subTest(case=case):
                listed.unlink(missing_ok=True)
                make()
                done = subprocess.run([sys.executable, "-I", str(GUARD)], capture_output=True, timeout=30,
                                      input=json.dumps({"prompt": "please " + word, "cwd": str(folder)}).encode("utf-8"),
                                      env=dict(os.environ, CLAUDE_PROJECT_DIR=str(folder)))
                self.assertEqual(done.returncode, 0, done.stderr.decode("utf-8"))
                answer = json.loads(done.stdout.decode("utf-8"))
                notice, context = answer["systemMessage"], answer["hookSpecificOutput"]["additionalContext"]
                for said in ("لا تُفحص", "قائد الفريق", "تجهيز المشروع", "not checked", "the lead", "project setup"):
                    self.assertIn(said, notice)
                for never in ("هذا الجهاز", "on this PC", "add them", "أضفها"):
                    self.assertNotIn(never, notice)
                self.assertIn("project-setup", context)
                self.assertIn("never create, open or fill it on this PC", context)
                self.assertNotIn("Start the pc-setup skill", context)   # nothing on this PC brings the list
        listed.write_text(word + "\n", encoding="utf-8")       # the first word: checking resumes at once
        code, message = run_guard({"prompt": "please " + word, "cwd": str(folder)})
        self.assertEqual(code, 2)
        self.assertIn(word, message)

    def test_a_broken_list_fails_closed_and_says_how_to_fix_it_never_rephrase(self):
        # dev1: the guard told the developer to rephrase a prompt that held no word, with a raw Python error. A list that
        # exists but cannot be used still stops every prompt (no setup mode for it), each way with its own fix.
        folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        listed = folder / "blocked-words.txt"
        os.environ["KIT_BLOCKED_WORDS"], saved = str(listed), os.environ["KIT_BLOCKED_WORDS"]
        self.addCleanup(os.environ.__setitem__, "KIT_BLOCKED_WORDS", saved)
        setup = 'powershell -ExecutionPolicy Bypass -File "%s"' % (folder / ".factory" / "tools" / "dev-pc" / "setup.ps1")

        def make_not_utf8():
            listed.write_bytes(b"\x81\x82\x83 word\n")

        def make_unreadable():
            listed.mkdir()

        def make_empty_exception():
            listed.write_text("word\n!   \n", encoding="utf-8")

        for name, make, says in (("not utf-8", make_not_utf8, "UTF-8"), ("unreadable", make_unreadable, "تعذّرت قراءة"),
                                 ("empty exception", make_empty_exception, "استثناء")):
            with self.subTest(case=name):
                shutil.rmtree(listed, ignore_errors=True) if listed.is_dir() else listed.unlink(missing_ok=True)
                make()
                code, message = run_guard({"prompt": "hello", "cwd": str(folder)})
                self.assertEqual(code, 2)
                self.assertIn(says, message)
                self.assertIn(setup, message)
                self.assertIn("ابدأ التجهيز", message)
                self.assertNotIn("أعد صياغتها", message)
                self.assertNotIn("Errno", message)
                self.assertNotIn("Traceback", message)

    def test_input_it_cannot_read_is_no_reason_to_rephrase(self):
        code, message = run_guard(b"not json")
        self.assertEqual(code, 2)
        self.assertNotIn("أعد صياغتها", message)
        self.assertIn("أرسلها مرة أخرى", message)

    def test_a_file_it_cannot_read_asks_to_drop_the_mention_not_to_rephrase(self):
        folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        (folder / "photo.png").write_bytes(b"\x89PNG")
        code, message = run_guard({"prompt": "look at @photo.png", "cwd": str(folder)})
        self.assertEqual(code, 2)
        self.assertIn("احذف الإشارة", message)
        self.assertNotIn("أعد صياغتها", message)


if __name__ == "__main__":
    unittest.main(verbosity=1)
