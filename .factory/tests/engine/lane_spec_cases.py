# The kit's check of the lane spec check: python -I .factory/tests/engine/lane_spec_cases.py <the kit's root> (run by test_lane_spec.py).
# .factory/tools/factory/lane_spec.py is run as a process on files of its own under a fresh temporary folder — no
# lane folder, no repository file but the two committed fixtures, their excerpt file and the template, and nothing of the
# kit is written; the one case that needs an excerpt file with other line ends runs a copy of lane_spec.py from a scratch
# tree of its own, whose root is the one that copy reads its excerpts from (Lane 706).
# SC1: the unfilled template .claude/skills/spec-feature/SPEC_TEMPLATE.md fails S2 once for each of its eleven sections.
# SC2: the committed fixtures pass — good.md (7 requirement numbers in 2 slices, a letter variant, every COVERAGE row
#      filled, a CONTEXT whose two excerpts are lines of fixtures/spec-check/excerpt.txt) and good-min.md (2 requirements,
#      no slices, a CONTEXT whose one location is new and whose last five subheadings are «none — <why>») — read with LF,
#      with CRLF and with a byte-order mark.
# SC3: one case per failure code, each made from good.md by one change, each exit 1 with that code alone — a marker a
#      «```» line inside an HTML comment, a «<!--» with no «-->», a «```» line inside a «````» block, a closing run of
#      two backticks behind an opening one, a «<!--» and a «-->» standing inside code spans, or a «```» line inside a
#      «~~~» block would have hidden, and a blank UNVERIFIED part standing behind a test name or behind a complete
#      entry, among them; and the cases that must stay exit 0 — a marker and a vague word that live inside a code span
#      of one or more backticks (one whose content holds a shorter run too), a quotation, a fenced block of backticks
#      (one closed by a longer run too) or of tildes, or an HTML comment (one holding a «```» line too), a complete
#      UNVERIFIED entry behind a test name, two complete entries in one cell, an escaped pipe inside a Proof cell's
#      test name, and the requirement numbers grouped out of ascending order across the slices. Lane 706
#      adds S10, the CONTEXT section's shape — a subheading missing, two swapped, Locations empty, a «none —» with no why,
#      an edge-case table without its header, one of two locations without its excerpt, a location and its excerpt with
#      different ranges, a malformed anchor, a Signatures block that is empty or blank, a «none —» line with a fenced block
#      beside it — and S11, an excerpt that is not
#      the file — one character changed, a range past the file's end, a path that does not exist — and the case that stays
#      exit 0: the excerpt file with CRLF line ends and trailing spaces.
# Lane 752 adds template 2: the marker «<!-- spec-template: 2 -->», S12 (the Tests table) and S13 (the
#      six tagged edge cases). good.md and good-min.md carry the marker; good-v1.md is today's good.md, and the cases above
#      are made from it, so S12 and S13 do not run on them; SC2 shows it passes and SC3 adds a case for each failure kind
#      of S12 and S13, each made from good.md by one change, and the cases that must stay exit 0.
# Lane 980 adds template 3: good-v3.md, a version-3 spec (S14 the marker's version, S13's eleven tags, S15 the Proof
#      table, S16 the Gate checks, S17 the Baseline, S18 the FILES list, S19 the Assert words, S20 the rulings), V3-ok with LF and
#      CRLF, one case per failure made from it by one change with exit 1 and its code and count alone, V2-baseline (the eighth
#      subheading refused in a version-2 spec) and V1-noncanonical-marker (a marker spelling its number «02» or «+2» is no marker).
#      Its verify round 0 adds: SC1 holds the whole code set; SC2 reads good-min.md and good-v1.md with CRLF too; a case per
#      defect it found in S14 to S20, two version-3 specs that must stay exit 0, and V2-frames-done and V2-frames-context,
#      a version-2 spec whose «### Proof», «### Gate checks» or «### Baseline» is read as content, as before version 3.
#      Its verify round 1 adds a case per defect it found — a marker of 5000 digits, a separator row shorter than its header,
#      prose beside a table, «none—<why>», a duplicate Baseline row with no Proof, a subsection heading with a suffix, «P2-P99»,
#      a checked span badly closed, a bare «- A9» — and three version-3 specs that must stay exit 0: a Log cell, a Checkpoint
#      with its Command cell, and a checked span, each written as a span of two backticks.
# Lane 867 adds SC-root (--root: the excerpts read from the gate's tree) and widens SC4 to the usage line, a root that is not
#      a folder and the exact stderr.
# SC4: usage and a file that cannot be read — exit 2, with no «spec-check:» line.
# One line per case, PASS or FAIL; exit 1 when any fails.
import decimal, importlib.util, io, os, re, shutil, subprocess, sys, tempfile

sys.stdout.reconfigure(encoding="utf-8")
if len(sys.argv) != 2:
    sys.exit("usage: python -I lane_spec_cases.py <path to the kit's root>")
root = os.path.abspath(sys.argv[1])
kit = os.path.join(root, "tools", "factory")
checker = os.path.join(kit, "lane_spec.py")
here = os.path.dirname(os.path.abspath(__file__))
fixtures = os.path.join(here, "fixtures", "lane-spec")
template = os.path.join(os.path.dirname(root), ".claude", "skills", "spec-feature", "SPEC_TEMPLATE.md")   # root is <product>/.factory
work = os.path.join(tempfile.mkdtemp(prefix="lane-spec-"), "spec-check")
SECTIONS = ("STORY", "CLARIFICATIONS", "GOAL", "FILES", "CONTEXT", "REQUIREMENTS", "COVERAGE", "REUSE", "DELETED", "DONE WHEN", "RULES")
failed = 0


def report(name, ok, detail=""):
    global failed
    failed += not ok
    print(f"{'PASS' if ok else 'FAIL'} {name}" + ("" if ok else f" — {detail}"))


def text_of(path):
    return io.open(path, encoding="utf-8-sig", newline="").read().replace("\r\n", "\n")


def run(*paths, by=checker):
    return subprocess.run([sys.executable, "-I", by, *paths], capture_output=True, text=True, encoding="utf-8", errors="replace")


def codes(out):
    """Every code the run printed, with how many lines carried it."""
    found = {}
    for code in re.findall(r"^FAIL (S\d+) ", out.replace("\r\n", "\n"), re.M):
        found[code] = found.get(code, 0) + 1
    return found


def put(name, text, newline="\n", bom=False):
    """One case's file under the scratch folder, written with the line ends and the mark the case asks for."""
    path = os.path.join(work, name)
    io.open(path, "w", encoding="utf-8-sig" if bom else "utf-8", newline=newline).write(text)
    return path


shutil.rmtree(work, ignore_errors=True)
os.makedirs(work)
GOOD = text_of(os.path.join(fixtures, "good.md"))
MIN = text_of(os.path.join(fixtures, "good-min.md"))
GOOD_V1 = text_of(os.path.join(fixtures, "good-v1.md"))


def changed(*pairs, base=None):
    """good-v1.md (or the base) with one change per pair; a pair whose old text is not there exactly once is this check's
    own defect. The cases written before template 2 are made from good-v1.md, which carries no marker."""
    text = GOOD_V1 if base is None else base
    for old, new in pairs:
        if text.count(old) != 1:
            raise SystemExit(f"spec-check check: «{old[:60]}» appears {text.count(old)} times in the base text, not once")
        text = text.replace(old, new)
    return text


# ---- SC1: the unfilled template
shape = run(template)
shape_codes = codes(shape.stdout)
# The whole set of codes, not S2's count alone: S6, S7 and S8 on the empty STORY, CLARIFICATIONS and COVERAGE passed
# beside it (Lane 980, verify round 0, A19).
report("SC1 the unfilled template fails S2 once for each of its eleven sections, no other code, and exits 1",
       shape.returncode == 1 and shape_codes == {"S2": 11}
       and all(f"FAIL S2 the section «## {name}» is empty" in shape.stdout for name in SECTIONS),
       f"exit {shape.returncode}, codes {shape_codes}: {shape.stdout.strip()[:400]}{shape.stderr.strip()[:200]}")

# ---- SC2: the fixtures pass, whatever their line ends and byte-order mark
accepted = {
    "good.md (LF)": put("good-lf.md", GOOD),
    "good.md (CRLF)": put("good-crlf.md", GOOD, newline="\r\n"),
    "good.md (CRLF and a byte-order mark)": put("good-bom.md", GOOD, newline="\r\n", bom=True),
    "good-min.md (LF)": put("min-lf.md", MIN),
    "good-min.md (CRLF)": put("min-crlf.md", MIN, newline="\r\n"),
    "good-v1.md (LF)": put("v1-lf.md", GOOD_V1),
    "good-v1.md (CRLF)": put("v1-crlf.md", GOOD_V1, newline="\r\n"),
    "good-v1.md (CRLF and a byte-order mark)": put("v1-bom.md", GOOD_V1, newline="\r\n", bom=True),
    "good-min.md (CRLF and a byte-order mark)": put("min-bom.md", MIN, newline="\r\n", bom=True),
}
read = {name: run(path) for name, path in accepted.items()}
report("SC2 good-v1.md, today's good.md with no marker, passes with LF, with CRLF and with CRLF and a byte-order mark: exit 0 and «spec-check: 0 failure(s)»",
       all(read[name].returncode == 0 and "spec-check: 0 failure(s)" in read[name].stdout for name in read if name.startswith("good-v1")),
       {name: (r.returncode, r.stdout.strip()[:200]) for name, r in read.items() if name.startswith("good-v1")})
report("SC2 the committed fixtures good.md and good-min.md pass with LF, with CRLF and with a byte-order mark: exit 0 and «spec-check: 0 failure(s)»",
       all(r.returncode == 0 and "spec-check: 0 failure(s)" in r.stdout for r in read.values()),
       {name: (r.returncode, r.stdout.strip()[:200]) for name, r in read.items() if r.returncode != 0})

# ---- SC3: one change, one code
MARKER = "[NEEDS CLARIFICATION: who owns the fifth part]"
FOURTH = "R4. The fourth requirement: 4 parts."
HEADER = "| R | Criterion | Proof |"
FIRST_ROW = "| R1 | AC1 | `Nothing.First` |"
FOURTH_ROW = "| R4 | — | `Nothing.Fourth` |"
SLICE_ONE = "### Slice 1 — the first three numbers"
EXCERPT_FILE = ".factory/tests/engine/fixtures/lane-spec/excerpt.txt"
LOCATION_FIRST = f"- `{EXCERPT_FILE}:2-3` — the first two lines of the excerpt.\n"
LOCATION_LAST = f"- `{EXCERPT_FILE}:5` — its last line.\n"
LOCATIONS = LOCATION_FIRST + LOCATION_LAST + "- `.factory/tools/factory/nothing.py` (new) — the script the plan adds.\n"
ANCHOR_LAST = f"`{EXCERPT_FILE}:5-5`\n"
EXCERPT_LAST = ANCHOR_LAST + "```\nfourth line of the excerpt\n```\n\n"
PATTERN = f"### Pattern\n- `{EXCERPT_FILE}:2-5` — four plain lines, one fact each.\n\n"
EDGE_HEADER = "| Case | Input | Expected | Test |"
EDGE = f"### Edge cases\n{EDGE_HEADER}\n|---|---|---|---|\n| no parts | `0` | `0` | `Nothing.First` |\n\n"
DO_NOT_NONE = "none — the fixture repeats no earlier lane's mistake."
FIRST_REQUIREMENT = "R1. The first requirement, with its own number: 1 part."
REFUSED = [
    ("S1-missing", "S1", "the REUSE heading renamed, so one of the eleven is missing",
     changed(("## REUSE\n", "## REUSED\n"))),
    ("S1-twice", "S1", "a second REUSE heading appended after RULES",
     GOOD + "\n## REUSE\nthe same heading a second time.\n"),
    ("S1-out-of-order", "S1", "REUSE and DELETED swapped, all eleven still there once",
     changed(("## REUSE\nSearched `.factory/tests/engine/fixtures/` for a plan to derive the cases from: none existed, so this one is written once\nand `good-min.md` is its short twin.\n\n## DELETED\nnone — the fixture adds a file and leaves nothing unused.\n",
              "## DELETED\nnone — the fixture adds a file and leaves nothing unused.\n\n## REUSE\nSearched `.factory/tests/engine/fixtures/` for a plan to derive the cases from: none existed, so this one is written once\nand `good-min.md` is its short twin.\n"))),
    ("S2-empty", "S2", "the REUSE section emptied",
     changed(("Searched `.factory/tests/engine/fixtures/` for a plan to derive the cases from: none existed, so this one is written once\nand `good-min.md` is its short twin.\n", ""))),
    ("S3-marker", "S3", "an open marker in plain text inside GOAL",
     changed(("## GOAL\n", f"## GOAL\n{MARKER}\n"))),
    ("S3-preamble", "S3", "an open marker in plain text above STORY, where no section reads it",
     changed(("\n## STORY\n", f"\n{MARKER}\n\n## STORY\n"))),
    ("S3-fence-in-comment", "S3", "a «```» line inside an HTML comment at the end of the file, then the marker in plain text after it",
     GOOD + f"\n<!--\n```\n-->\n{MARKER}\n"),
    ("S3-unclosed-comment", "S3", "a «<!--» with no «-->» after it at the end of the file, then the marker in plain text after it",
     GOOD + f"\n<!--\n{MARKER}\n"),
    ("S3-short-fence-inside-a-longer-one", "S3", "a «```» line inside a block opened with «````», which closes it in Markdown no more than it does here, then the marker in plain text after the real closer",
     GOOD + f"\n````\n```\n````\n{MARKER}\n"),
    ("S3-mismatched-backtick-runs", "S3", "the marker between one opening backtick and a closing run of two, which closes no code span",
     changed(("\n## STORY\n", f"\na `{MARKER}`` b\n\n## STORY\n"))),
    ("S3-comment-opener-in-a-span", "S3", "a «<!--» and a «-->» each inside an inline code span, with the marker in plain text between them",
     GOOD + f"\na `<!--` b\n{MARKER}\na `-->` b\n"),
    ("S3-tilde-fence-not-closed-by-backticks", "S3", "a «~~~» block holding a «```» line, then the marker in plain text after the real closer",
     GOOD + f"\n~~~\n```\n~~~\n{MARKER}\n"),
    ("S4-gap", "S4", "R6 and its COVERAGE row deleted, so the numbers no longer run R1…R6",
     changed(("R6. The sixth requirement: 6 parts.\n", ""), ("| R6 | — | `Nothing.Sixth` |\n", ""))),
    ("S4-twice", "S4", "R6 written a second time",
     changed(("R6. The sixth requirement: 6 parts.\n", "R6. The sixth requirement: 6 parts.\nR6. The sixth requirement, written twice.\n"))),
    ("S4-unnumbered", "S4", "an unnumbered requirement at column 0",
     changed(("R7. The seventh requirement: 7 parts.\n", "R7. The seventh requirement: 7 parts.\n- an eighth requirement with no number.\n"))),
    ("S5-vague", "S5", "a requirement that says «properly» instead of a number",
     changed((FOURTH, "R4. The fourth requirement works properly."))),
    ("S5-plain", "S5", "the same two words as plain prose that a code span and a quotation would have excused",
     changed((FOURTH, "R4. The fourth requirement sets overflow visible and runs as needed."))),
    ("S5-done-when", "S5", "a DONE WHEN line that says «as needed» instead of a number",
     changed(("2. Each slice's checkpoint ends with the line `exit=0`.", "2. Each slice's checkpoint is run as needed."))),
    ("S6-no-date", "S6", "the date taken out of STORY",
     changed(("(read 2026-11-13)", "(read lately)"))),
    ("S7-form", "S7", "a CLARIFICATIONS line that is no «Q → A» line",
     changed(("- 2026-11-13 Q: Which shape does a plan take? → A: The eleven sections of the template.", "- Which shape does a plan take?"))),
    ("S8-extra-row", "S8", "a COVERAGE row for an R999 that REQUIREMENTS does not declare",
     changed((HEADER + "\n", HEADER + "\n| R999 | — | `Nothing.Extra` |\n"))),
    ("S8-row-twice", "S8", "a second COVERAGE row for R1",
     changed((FIRST_ROW, FIRST_ROW + "\n| R1 | AC1 | `Nothing.FirstAgain` |"))),
    ("S8-no-row", "S8", "R6 kept in REQUIREMENTS with its COVERAGE row deleted",
     changed(("| R6 | — | `Nothing.Sixth` |\n", ""))),
    ("S8-undeclared-ac", "S8", "a Criterion cell naming an AC999 that STORY does not declare",
     changed(("| R2 | AC2 |", "| R2 | AC999 |"))),
    ("S8-criterion-off-its-row", "S8", "AC3 moved off R3 onto an extra R999 row, so every AC is still somewhere in the table",
     changed(("| R3 | AC3 |", "| R3 | — |"), (HEADER + "\n", HEADER + "\n| R999 | AC3 | `Nothing.Extra` |\n"))),
    ("S8-header-twice", "S8", "the COVERAGE header written a second time",
     changed(("\n## REUSE\n", f"\n{HEADER}\n\n## REUSE\n"))),
    ("S8-proof-not-a-test", "S8", "a Proof cell holding a backticked name in neither of the two forms",
     changed((FOURTH_ROW, "| R4 | — | `not-a-test` |"))),
    ("S8-proof-unverified-short", "S8", "a Proof cell «UNVERIFIED — not run», two parts instead of four",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED — not run |"))),
    ("S8-proof-unverified-check-only", "S8", "a Proof cell «UNVERIFIED — check», with nothing after it",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED — check |"))),
    ("S8-proof-blank-check", "S8", "an UNVERIFIED Proof whose check is blank",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED —  — no test reaches it — the saved log |"))),
    ("S8-proof-blank-why", "S8", "an UNVERIFIED Proof whose reason is blank",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED — the fourth part —  — the saved log |"))),
    ("S8-proof-blank-substitute", "S8", "an UNVERIFIED Proof whose substitute is blank",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED — the fourth part — no test reaches it — |"))),
    ("S8-proof-blank-part-behind-a-test", "S8", "a Proof naming a test and then an UNVERIFIED entry whose reason is blank",
     changed((FOURTH_ROW, "| R4 | — | `Nothing.Fourth`; UNVERIFIED — the fourth part —  — the saved log |"))),
    ("S8-proof-second-unverified-entry", "S8", "a Proof holding two UNVERIFIED entries, the second with a blank reason",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED — the fourth part — no test reaches it — the saved log; UNVERIFIED — the fifth part —  — the saved log |"))),
    ("S9-before-first-slice", "S9", "R1 moved above the first slice heading",
     changed((SLICE_ONE + "\n" + FIRST_REQUIREMENT, FIRST_REQUIREMENT + "\n" + SLICE_ONE))),
    ("S9-no-checkpoint", "S9", "the Checkpoint line of slice 2 deleted",
     changed(("Checkpoint: `python -I .factory/tools/factory/nothing.py --all`\n", ""))),
    ("S9-gap", "S9", "the second slice numbered 3",
     changed(("### Slice 2 — the rest", "### Slice 3 — the rest"))),
    ("S9-no-slices", "S9", "the two slice headings and their Checkpoint lines deleted, leaving 7 requirement numbers ungrouped",
     changed((SLICE_ONE + "\n", ""), ("### Slice 2 — the rest\n", ""),
             ("Checkpoint: `python -I .factory/tools/factory/nothing.py`\n", ""), ("Checkpoint: `python -I .factory/tools/factory/nothing.py --all`\n", ""))),
    ("S9-blank-checkpoint", "S9", "the first slice's Checkpoint command made of spaces alone inside its backticks",
     changed(("Checkpoint: `python -I .factory/tools/factory/nothing.py`\n", "Checkpoint: `   `\n"))),
    ("S3-indented-fence", "S3", "the marker between two «~~~» lines indented by four spaces, which Markdown does not read as a fence",
     GOOD + f"\n    ~~~\n{MARKER}\n    ~~~\n"),
    ("S3-escaped-backticks", "S3", "the marker between two backslash-escaped backticks, which are literal backticks and open no span",
     changed(("## GOAL\n", f"## GOAL\n\\`{MARKER}\\`\n"))),
    ("S3-backslash-ending-a-span", "S3", "the marker after a code span whose content ends in a backslash, which escapes nothing inside a span",
     GOOD + "\n`C:\\` " + MARKER + " `after`\n"),
    ("S8-entry-cut-at-the-dash", "S8", "a Proof naming a test and then an UNVERIFIED entry cut after its dash, with no part at all",
     changed((FOURTH_ROW, "| R4 | — | `Nothing.Fourth`; UNVERIFIED —"))),
    ("S9-slice-without-a-name", "S9", "the first slice heading left as «### Slice 1», without the name R10 asks for",
     changed((SLICE_ONE, "### Slice 1"))),
    # S10 and S11 (Lane 706, a work item): the CONTEXT section's shape, and its excerpts against the file on disk
    ("S10-subheading-missing", "S10", "the «### Pattern» subheading and its line deleted",
     changed((PATTERN, ""))),
    ("S10-subheadings-swapped", "S10", "«### Pattern» and «### Edge cases» swapped, all seven still there once",
     changed((PATTERN + EDGE, EDGE + PATTERN))),
    ("S10-locations-empty", "S10", "the three location lines deleted, leaving «### Locations» with nothing under it",
     changed((LOCATIONS, ""))),
    ("S10-none-without-why", "S10", "«### Do not» holding «none —» with nothing after the dash",
     changed((DO_NOT_NONE, "none —"))),
    ("S10-edge-table-without-header", "S10", "the edge-case table's header line deleted, its rows left",
     changed((EDGE_HEADER + "\n", ""))),
    ("S10-location-without-excerpt", "S10", "one of the two locations that are not new left without its excerpt",
     changed((EXCERPT_LAST, ""))),
    ("S10-ranges-disagree", "S10", "the first location's range changed to 2-4, its excerpt left at 2-3",
     changed((LOCATION_FIRST, LOCATION_FIRST.replace("excerpt.txt:2-3", "excerpt.txt:2-4")))),
    ("S10-malformed-anchor", "S10", "the last excerpt's anchor written without its range end, the first left valid",
     changed((ANCHOR_LAST, f"`{EXCERPT_FILE}:5`\n"))),
    ("S10-empty-signature-block", "S10", "«### Signatures» holding only an empty fenced block, no signature in it",
     changed(("```\ndef nothing(parts: int) -> int\n```", "```\n```"))),
    ("S10-blank-signature-block", "S10", "«### Signatures» holding only a fenced block of blank lines",
     changed(("```\ndef nothing(parts: int) -> int\n```", "```\n   \n\n```"))),
    ("S10-none-beside-a-block", "S10", "«### Do not» holding its «none — <why>» line and a fenced block of text after it",
     changed((DO_NOT_NONE, DO_NOT_NONE + "\n```\nrepeat the earlier lane's mistake\n```"))),
    ("S10-none-beside-an-empty-block", "S10", "«### Do not» holding its «none — <why>» line and an empty fenced block after it",
     changed((DO_NOT_NONE, DO_NOT_NONE + "\n```\n```"))),
    ("S11-one-character", "S11", "one character of the first excerpt changed",
     changed(("second line of the excerpt\n```", "second line of the exzerpt\n```"))),
    ("S11-range-past-the-end", "S11", "the last location and its excerpt both made 5-9, past the file's last line",
     changed((LOCATION_LAST, LOCATION_LAST.replace("excerpt.txt:5`", "excerpt.txt:5-9`")),
             (ANCHOR_LAST, ANCHOR_LAST.replace(":5-5`", ":5-9`")))),
    ("S11-no-such-file", "S11", "the last location and its excerpt both naming a file that does not exist",
     changed((LOCATION_LAST, LOCATION_LAST.replace("excerpt.txt", "no-such-excerpt.txt")),
             (ANCHOR_LAST, ANCHOR_LAST.replace("excerpt.txt", "no-such-excerpt.txt")))),
]
for name, code, what, text in REFUSED:
    result = run(put(f"{name}.md", text))
    got = codes(result.stdout)
    report(f"SC3 {name} ({what}): exit 1 with {code} alone",
           result.returncode == 1 and set(got) == {code},
           f"exit {result.returncode}, codes {got}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

ACCEPTED = [
    ("S3-span", "the same marker above STORY, inside an inline code span",
     changed(("\n## STORY\n", f"\n`{MARKER}`\n\n## STORY\n"))),
    ("S3-double-span", "the same marker above STORY, inside a code span of two backticks",
     changed(("\n## STORY\n", f"\n``{MARKER}``\n\n## STORY\n"))),
    ("S3-span-holding-a-shorter-run", "the same marker inside a span of one backtick whose content holds a run of two, which closes nothing",
     changed(("\n## STORY\n", f"\n`a``{MARKER}`\n\n## STORY\n"))),
    ("S3-span-opening-a-line", "the same marker after a line that opens with an inline code span of three backticks, which is no fence",
     changed(("\n## STORY\n", f"\n```example``` and a word after it\n\n{MARKER.replace('[', '`[').replace(']', ']`')}\n\n## STORY\n"))),
    ("S8-proof-test-named-after-unverified", "a Proof naming a test whose case name holds the words of an UNVERIFIED entry",
     changed((FOURTH_ROW, "| R4 | — | `check.py › shows UNVERIFIED — status` |"))),
    ("S3-marker-in-a-comment-holding-a-fence", "the same marker inside an HTML comment that also holds a «```» line",
     GOOD + f"\n<!--\n```\n{MARKER}\n```\n-->\n"),
    ("S3-longer-fence-closing-a-shorter-one", "the same marker inside a block opened with «```» and closed with «````», which Markdown allows",
     GOOD + f"\n```\n{MARKER}\n````\n"),
    ("S3-tilde-fence", "the same marker above STORY, inside a «~~~» fenced block, which Markdown allows beside «```»",
     GOOD + f"\n~~~\n{MARKER}\n~~~\n"),
    ("S3-fence", "the same marker above STORY, inside a fenced code block",
     changed(("\n## STORY\n", f"\n```\n{MARKER}\n```\n\n## STORY\n"))),
    ("S3-comment", "the same marker above STORY, inside an HTML comment",
     changed(("\n## STORY\n", f"\n<!-- {MARKER} -->\n\n## STORY\n"))),
    ("S5-letter-outside-ascii", "a vague word carrying a letter of another script before it, so it is part of a longer token and not a word",
     changed((FOURTH, "R4. The token is éfast and the Arabic سfast is one too: 4 parts."))),
    ("S5-quote-across-a-line", "a vague word inside a \"…\" quotation that is broken across a line, as a hard-wrapped paragraph breaks one",
     changed((FOURTH, 'R4. The fourth requirement quotes "works\nproperly" and counts: 4 parts.'))),
    ("S5-span-and-quote", "the two words of S5-plain, one inside a code span and one inside a «…» quotation",
     changed((FOURTH, "R4. The fourth requirement sets `overflow: visible` and refuses the rule «as needed»: 4 parts."))),
    ("S4-unordered", "the requirement numbers grouped out of ascending order across the two slices",
     changed(("R3. The third requirement: 3 parts.\n", ""),
             ("R7. The seventh requirement: 7 parts.\n", "R7. The seventh requirement: 7 parts.\nR3. The third requirement: 3 parts.\n"))),
    ("S8-other-tables", "a fixture table and a paragraph of their own before the coverage table the header opens",
     changed(("## COVERAGE\n" + HEADER,
              "## COVERAGE\nA paragraph of its own, and a table the check reads past:\n\n| Case | What it changes |\n|---|---|\n| one | the first thing |\n\n" + HEADER))),
    ("S8-proof-test-and-entry", "a Proof naming a test and then a complete UNVERIFIED entry, its four parts filled",
     changed((FOURTH_ROW, "| R4 | — | `Nothing.Fourth`; UNVERIFIED — the fourth part on another machine — no test of this repository reaches it — the saved log |"))),
    ("S8-proof-escaped-pipe", "a Proof naming a test whose case name holds an escaped pipe",
     changed((FOURTH_ROW, r"| R4 | — | `check.py › accepts a \| b` |"))),
    ("S8-proof-two-unverified-entries", "a Proof holding two complete UNVERIFIED entries, each with its four parts",
     changed((FOURTH_ROW, "| R4 | — | UNVERIFIED — the fourth part — no test reaches it — the saved log; UNVERIFIED — the fifth part — no test reaches it either — the second saved log |"))),
    ("S8-proof-forms", "the three Proof forms side by side — Class.Method, <file> › <case> and a complete UNVERIFIED entry",
     changed((FOURTH_ROW, "| R4 | — | `Tests.Case` |"),
             ("| R6 | — | `Nothing.Sixth` |", "| R6 | — | `check.py › case` |"),
             ("| R7 | — | `Nothing.Seventh` |", "| R7 | — | UNVERIFIED — the seventh part — no test of this repository reaches it — the saved log of the run |"))),
    ("S9-slices-under-six", "the short fixture's two requirements grouped in one slice, although six or fewer need none",
     MIN.replace("R1. The first requirement: 1 part.", "### Slice 1 — both of them\nR1. The first requirement: 1 part.")
        .replace("R2. The second requirement: 2 parts.", "R2. The second requirement: 2 parts.\nCheckpoint: `python -I .factory/tools/factory/nothing.py`")),
]
for name, what, text in ACCEPTED:
    result = run(put(f"ok-{name}.md", text))
    report(f"SC3 {name} ({what}): exit 0",
           result.returncode == 0 and "spec-check: 0 failure(s)" in result.stdout,
           f"exit {result.returncode}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

# Lane 752: template 2 — a spec whose first lines hold «<!-- spec-template: 2 -->» is also held to S12, the
# Tests table of COVERAGE, and S13, the six tagged cases of Edge cases. good.md is such a spec, so each case below is made from
# it by one change, exit 1 with its code alone; good-v1.md is today's good.md, with no marker, and the legacy cases above are
# made from it, so S12 and S13 do not run on them.
TESTS_HEAD = "| Test | Arrange | Act | Assert |"
SEVENTH_TEST = "| `Nothing.Seventh` | a plan of seven parts | the check runs on it | `7 requirement numbers, 2 slices` |"
FOURTH_TEST = "| `Nothing.Fourth` | a plan of four parts | the check runs on it | `4 requirement numbers` |"
FIRST_TEST = "| `Nothing.First` | a plan of one part | the check runs on it | `0 failures` |"
EMPTY_ROW = "| [empty] no parts | `0` | `0` | `Nothing.First` |"
BLANK_ROW = "| [blank] a part made of spaces | `\" \"` | n/a — the plan counts parts and never reads their text | — |"
EXISTS_ROW = "| [exists] the plan's file already there | its path | the file is read, not made again | `Nothing.Sixth` |"
TESTS_TABLE_START = GOOD.index("\n" + TESTS_HEAD)
TESTS_TABLE = GOOD[TESTS_TABLE_START:GOOD.index("\n## REUSE")]
MARKER_LINE = "<!-- spec-template: 2 -->\n"


def changed_2(*pairs):
    return changed(*pairs, base=GOOD)


def all_unverified(text):
    """good.md's every Proof cell replaced by a complete UNVERIFIED entry, its Tests table removed."""
    out = re.sub(r"^(\| R\d+[a-z]? \| [^|]+ \| ).*\|$", r"\1UNVERIFIED — the case — no test reaches it — the saved log |", text, flags=re.M)
    return out.replace(TESTS_TABLE, "")


REFUSED_2 = [
    ("S12-header-missing", "S12", "the Tests table's header written «Asserts», so the header is there no time",
     changed_2((TESTS_HEAD, "| Test | Arrange | Act | Asserts |"))),
    ("S12-header-twice", "S12", "the Tests table's header written a second time inside COVERAGE",
     changed_2((TESTS_TABLE, TESTS_TABLE + "\n" + TESTS_HEAD))),
    ("S12-row-cells", "S12", "the last Tests row with three cells instead of four",
     changed_2((SEVENTH_TEST, "| `Nothing.Seventh` | a plan of seven parts | `7 requirement numbers, 2 slices` |"))),
    ("S12-test-cell", "S12", "the first Tests row's Test cell without its backticks",
     changed_2((FIRST_TEST, FIRST_TEST.replace("`Nothing.First`", "Nothing.First", 1)))),
    ("S12-no-row", "S12", "the Tests row of Nothing.Seventh deleted, its Proof left",
     changed_2((SEVENTH_TEST + "\n", ""))),
    ("S12-two-rows", "S12", "the Tests row of Nothing.Fourth written twice",
     changed_2((FOURTH_TEST, FOURTH_TEST + "\n" + FOURTH_TEST))),
    ("S12-orphan-row", "S12", "a Tests row for Nothing.Extra, which no Proof cell names",
     changed_2((SEVENTH_TEST, SEVENTH_TEST + "\n| `Nothing.Extra` | a plan nobody names | the check runs on it | `0 failures` |"))),
    ("S12-empty-cell", "S12", "the Arrange cell of the first Tests row made of a dash alone",
     changed_2((FIRST_TEST, FIRST_TEST.replace("a plan of one part", "—")))),
    ("S12-assert-without-code", "S12", "the Assert cell of the first Tests row in plain text, with no inline code",
     changed_2((FIRST_TEST, FIRST_TEST.replace("`0 failures`", "no failures")))),
    ("S13-tag-missing", "S13", "the row that begins with the tag [exists] deleted",
     changed_2((EXISTS_ROW + "\n", ""))),
    ("S13-na-without-why", "S13", "the Expected cell of the [blank] row made «n/a» alone",
     changed_2((BLANK_ROW, BLANK_ROW.replace("n/a — the plan counts parts and never reads their text", "n/a")))),
    ("S13-blank-expected", "S13", "the Expected cell of the [empty] row left blank",
     changed_2((EMPTY_ROW, "| [empty] no parts | `0` |  | `Nothing.First` |"))),
    ("S13-na-with-a-test", "S13", "the [empty] row answered «n/a — <why>» but with a test in its Test cell",
     changed_2((EMPTY_ROW, "| [empty] no parts | `0` | n/a — the input is required | `Nothing.First` |"))),
    ("S10-none-in-template-2", "S10", "the Edge cases table replaced by a «none — <why>» line, which only a spec before template 2 may hold",
     changed_2(("### Edge cases\n" + GOOD[GOOD.index("| Case | Input"):GOOD.index("\n### Do not")], "### Edge cases\nnone — nothing to decide.\n"))),
]
# Most cases name one failure line; these three hold two, because the one change breaks the row and leaves its test with none.
TWO_LINES = {"S12-row-cells", "S12-test-cell", "S13-na-without-why"}
for name, code, what, text in REFUSED_2:
    result = run(put(f"{name}.md", text))
    got = codes(result.stdout)
    report(f"SC3 {name} ({what}): exit 1 with {code} alone",
           result.returncode == 1 and set(got) == {code} and (name in TWO_LINES or got[code] == 1),
           f"exit {result.returncode}, codes {got}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

ACCEPTED_2 = [
    ("S12-no-test-named", "every Proof cell an UNVERIFIED entry and the Tests table absent, so no test is named",
     all_unverified(GOOD)),
    ("S12-test-named-twice", "Nothing.First named by the Proof of R1 and of R4, with one Tests row for it and none for Nothing.Fourth",
     changed_2(("| R4 | — | `Nothing.Fourth` |", "| R4 | — | `Nothing.First` |"), (FOURTH_TEST + "\n", ""))),
    ("S12-escaped-pipe", "a test whose case name holds an escaped pipe, named in R4's Proof and in its Tests row",
     changed_2(("| R4 | — | `Nothing.Fourth` |", r"| R4 | — | `check.py › accepts a \| b` |"),
               (FOURTH_TEST, r"| `check.py › accepts a \| b` | a plan of four parts | the check runs on it | `4 requirement numbers` |"))),
    ("S13-na-with-its-why", "the [blank] row answered «n/a — <why>» with «—» in its Test cell (good.md's own form)", GOOD),
    ("S12-no-marker", "good.md without its marker line and without its Tests table, so it is a spec before template 2",
     changed_2((MARKER_LINE, ""), (TESTS_TABLE, ""))),
]
for name, what, text in ACCEPTED_2:
    result = run(put(f"ok-{name}.md", text))
    report(f"SC3 {name} ({what}): exit 0",
           result.returncode == 0 and "spec-check: 0 failure(s)" in result.stdout,
           f"exit {result.returncode}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")


# Lane 980: template 3 — good-v3.md carries «<!-- spec-template: 3 -->», so it is held to S12, S13 with eleven tags and
# S14 to S20. Each case below is made from it by one change (V2-baseline and V3-first-marker from good.md; V1-noncanonical-marker
# from good-v1.md), exit 1 with its code and count alone.
GOOD_V3 = text_of(os.path.join(fixtures, "good-v3.md"))
V3_TAGS = ("[concurrent]", "[cancelled]", "[fails midway]", "[resumed]", "[stale]")
V3_PROOF_START = GOOD_V3.index("### Proof\n")
V3_PROOF = GOOD_V3[V3_PROOF_START:GOOD_V3.index("### Gate checks\n")]
V3_GATE = "### Gate checks\nnone — a fixture lane: no screen, API or database is touched.\n"
V3_CONDITIONS = ("1. Both slices' checkpoints pass after the last edit: P1 and P2.\n"
                 "2. The check prints `spec-check: 0 failure(s)` for this file and exits 0: P2.\n")
V3_PIPE = "Checkpoint: `echo ok | grep -x ok`"
V3_FILES_CODE = "- `.factory/tools/factory/nothing.py` (new) — [code] — the script the plan adds.\n"
V3_P2_ROW = "| P2 | not run — the script does not exist before the lane | `SCOUT.md — Baseline` |\n"
V3_SECOND_TEST = "| `Nothing.Second` | a plan of two parts | the check runs on it | `exit 0` |"
V3_PROOF_HEAD = "| Proof | Command | Log | Expected line |\n"
V3_P2_PROOF = "| P2 | `python -I .factory/tools/factory/nothing.py --all` | `p2.log` | the last line `exit=0` |\n"
V3_BASELINE_TABLE = ("| Proof | At baseline | Source |\n|---|---|---|\n| P1 | `0 failures` | `SCOUT.md — Baseline` |\n"
                     + V3_P2_ROW)
V3_GATE_TABLE = ("### Gate checks\n| Gate check | Why the lane cannot run it |\n|---|---|\n"
                 "| the render | no browser runs in the lane |\n")
V3_OTHER_TABLE = "\n| Other | Note |\n|---|---|\n| P99 | y |\n"
V3_CLOSING = "Every other file is hands-off.\n"
V3_NEW_LOCATION = "- `.factory/tools/factory/nothing.py` (new) — the script the plan adds.\n"
V3_RULINGS = "\n## AMENDMENTS — test\n"
V3_HUGE = "1" * 5000
V3_SEPARATOR_4 = "|---|---|---|---|\n"
V3_SEPARATOR_1 = "|---|\n"
V3_PROSE = "A line of prose under the table.\n"
V3_P1_ROW = "| P1 | `0 failures` | `SCOUT.md — Baseline` |\n"
V3_CHECKED = "checked: `.factory/tests/engine/fixtures/lane-spec/excerpt.txt:2`"
V3_P2_COMMAND = "`python -I .factory/tools/factory/nothing.py --all`"
V3_TICKED_COMMAND = "`` echo `ok` ``"
# The end of good.md's and good-v1.md's GOAL line, and a clarification marker after two backslashes: the baseline checker
# opens no span at a backtick a backslash stands before, so it reads the marker as plain text (S3).
V1_GOAL_END = "every refusal case is one change away from it.\n"
ESCAPED_MARKER = "\\\\`[NEEDS CLARIFICATION: x]`"
five_rows = [re.search(r"^\| " + re.escape(tag) + r"[^\n]*\n", GOOD_V3, re.M).group(0) for tag in V3_TAGS]


def changed_3(*pairs):
    return changed(*pairs, base=GOOD_V3)


# name, what, text, the codes the run must print and how many of each, words the output must hold
REFUSED_3 = [
    ("V3-S14-version", "good-v3.md with only its marker number changed from 3 to 4, «### Baseline» left in place",
     changed_3(("<!-- spec-template: 3 -->", "<!-- spec-template: 4 -->")), {"S14": 1}, ()),
    ("V3-first-marker", "good.md with a version-4 marker on the line before its version-2 marker",
     changed_2((MARKER_LINE, "<!-- spec-template: 4 -->\n" + MARKER_LINE)), {"S14": 1}, ("the marker names version 4",)),
    ("V3-S13-five-tags", "good-v3.md without its five rows tagged [concurrent] to [stale]",
     changed_3(*((row, "") for row in five_rows)), {"S13": 5}, V3_TAGS),
    ("V3-S17-missing-row", "good-v3.md without the Baseline row of P2",
     changed_3((V3_P2_ROW, "")), {"S17": 1}, ("P2",)),
    ("V3-S15-no-proof", "good-v3.md without its «### Proof» subsection and table, its Gate checks and Baseline left",
     changed_3((V3_PROOF, "")), {"S15": 1}, ()),
    ("V3-S15-checkpoint", "good-v3.md with only the pipe Checkpoint's last character changed",
     changed_3((V3_PIPE, V3_PIPE[:-2] + "l`")), {"S15": 1}, ()),
    ("V3-S15-no-conditions", "good-v3.md without its numbered DONE WHEN lines, both subsections left",
     changed_3((V3_CONDITIONS, "")), {"S15": 1}, ("no numbered condition before the subsections",)),
    ("V3-S15-unnamed", "good-v3.md with one numbered DONE WHEN line naming no P id",
     changed_3(("exits 0: P2.\n", "exits 0.\n")), {"S15": 1}, ()),
    ("V3-S16-no-gate", "good-v3.md without its «### Gate checks» subsection",
     changed_3((V3_GATE, "")), {"S16": 1}, ()),
    ("V3-S18-untagged", "good-v3.md with [code] removed from the FILES bullet of a path Locations names",
     changed_3((V3_FILES_CODE, V3_FILES_CODE.replace("[code]", ""))), {"S18": 1},
     ("FAIL S18 FILES line 17 is no bullet", ".factory/tools/factory/nothing.py")),
    ("V3-S18-location", "good-v3.md with the FILES bullet of a path Locations names removed",
     changed_3((V3_FILES_CODE, "")), {"S18": 1}, (".factory/tools/factory/nothing.py",)),
    ("V3-S19-vague", "good-v3.md with the word «works» outside the inline code of one Assert cell",
     changed_3((V3_SECOND_TEST, V3_SECOND_TEST.replace("`exit 0` |", "`exit 0` and it works |"))), {"S19": 1}, ("works",)),
    ("V3-S20-ruling", "good-v3.md with an AMENDMENTS section holding a ruling with no «weighed:» and no «checked:»",
     GOOD_V3 + "\n## AMENDMENTS — test\n- A1 rejected — no reason given\n", {"S20": 1}, ("A1",)),
    ("V3-S20-not-a-ruling", "good-v3.md with an AMENDMENTS line «- Aone …» that is no ruling's id",
     GOOD_V3 + "\n## AMENDMENTS — test\n- Aone rejected — weighed: x — checked: none — y\n", {"S20": 1}, ()),
    ("V2-baseline", "good.md with a «### Baseline» subheading after «### Do not», which a version-2 spec does not have",
     changed_2(("none — the fixture repeats no earlier lane's mistake.\n",
                "none — the fixture repeats no earlier lane's mistake.\n\n### Baseline\nnone — test\n")), {"S10": 1}, ()),
    # Lane 980, verify round 0: each case below passed, or failed with another code, before its fix.
    ("V3-S14-long-version", "good-v3.md with its marker naming a number of 21 digits, written whole in the failure",
     changed_3(("<!-- spec-template: 3 -->", "<!-- spec-template: 123456789012345678901 -->")), {"S14": 1},
     ("the marker names version 123456789012345678901;",)),
    ("V3-S15-header-after", "good-v3.md with a wrong header opening the Proof table and the right one after it in the same table",
     changed_3((V3_PROOF_HEAD, "| Proof | Cmd | Log | Expected line |\n|---|---|---|---|\n" + V3_PROOF_HEAD)), {"S15": 1}, ()),
    ("V3-S15-blank-row", "good-v3.md with an all-blank row added to the Proof table",
     changed_3((V3_P2_PROOF, V3_P2_PROOF + "|  |  |  |  |\n")), {"S15": 1}, ("is blank",)),
    ("V3-S15-continuation", "good-v3.md whose second numbered DONE WHEN line names its P id on a continuation line only",
     changed_3(("exits 0: P2.\n", "exits 0:\n   P2.\n")), {"S15": 1}, ("names no P id",)),
    ("V3-S15-after-subsection", "good-v3.md with its numbered DONE WHEN lines moved under a «### Notes» after Gate checks",
     changed_3((V3_CONDITIONS, ""), (V3_GATE, V3_GATE + "\n### Notes\n" + V3_CONDITIONS)), {"S15": 1},
     ("no numbered condition before the subsections",)),
    ("V3-S16-second-table", "good-v3.md with a Gate checks table and a second table of another header under it",
     changed_3((V3_GATE, V3_GATE_TABLE + V3_OTHER_TABLE)), {"S16": 1}, ()),
    ("V3-S16-none-fence", "good-v3.md with a fenced block beside its Gate checks «none — <why>» line",
     changed_3((V3_GATE, V3_GATE + "```\nmore\n```\n")), {"S16": 1}, ()),
    ("V3-S17-second-table", "good-v3.md with a second table of another header under its Baseline table",
     changed_3((V3_P2_ROW, V3_P2_ROW + V3_OTHER_TABLE)), {"S17": 1}, ()),
    ("V3-S17-blank-row", "good-v3.md with an all-blank row added to the Baseline table",
     changed_3((V3_P2_ROW, V3_P2_ROW + "|  |  |  |\n")), {"S17": 1}, ("is blank",)),
    ("V3-S17-none-no-why", "good-v3.md with its Baseline table replaced by «none —» with no why",
     changed_3((V3_BASELINE_TABLE, "none —\n")), {"S17": 1}, ()),
    ("V3-S18-no-closing", "good-v3.md without the closing hands-off line of FILES",
     changed_3((V3_CLOSING, "")), {"S18": 1}, ()),
    ("V3-S18-two-closing", "good-v3.md with the closing hands-off line of FILES written twice",
     changed_3((V3_CLOSING, V3_CLOSING + V3_CLOSING)), {"S18": 1}, ()),
    ("V3-S18-fence", "good-v3.md with a fenced block among the FILES bullets",
     changed_3((V3_CLOSING, "```\nnot a bullet\n```\n" + V3_CLOSING)), {"S18": 1}, ()),
    ("V3-S18-location-no-reason", "good-v3.md with a Locations line naming a path without its why and that path's FILES bullet removed",
     changed_3((V3_FILES_CODE, ""), (V3_NEW_LOCATION, "- `.factory/tools/factory/nothing.py` (new)\n")), {"S18": 1},
     (".factory/tools/factory/nothing.py",)),
    ("V3-S19-hyphen", "good-v3.md with «expected-count» outside the inline code of one Assert cell",
     changed_3((V3_SECOND_TEST, V3_SECOND_TEST.replace("`exit 0` |", "`exit 0` with expected-count |"))), {"S19": 1},
     ("expected",)),
    ("V3-S20-empty-weighed", "good-v3.md with a ruling whose «weighed:» holds no text",
     GOOD_V3 + V3_RULINGS + "- A1 kept — accepted. weighed: — checked: none — y\n", {"S20": 1}, ("A1",)),
    ("V3-S20-unchecked", "good-v3.md with a ruling that writes «unchecked:» in place of «checked:»",
     GOOD_V3 + V3_RULINGS + "- A1 kept — accepted. weighed: x — unchecked: none — y\n", {"S20": 1}, ("A1",)),
    ("V3-S20-checked-in-code", "good-v3.md with a ruling whose only «checked:» stands inside an inline code span",
     GOOD_V3 + V3_RULINGS + "- A1 kept — accepted. weighed: x — `checked: none — y`\n", {"S20": 1}, ("A1",)),
    # Lane 980, verify round 1: each case below passed, or failed another way, before its fix.
    ("V3-S14-huge-version", "good-v3.md with its marker naming a number of 5000 digits, past Python's limit for int()",
     changed_3(("<!-- spec-template: 3 -->", f"<!-- spec-template: {V3_HUGE} -->")), {"S14": 1},
     (f"the marker names version {V3_HUGE};",)),
    ("V3-S15-short-separator", "good-v3.md with the Proof table's separator row of one cell under a header of four",
     changed_3((V3_PROOF_HEAD + V3_SEPARATOR_4, V3_PROOF_HEAD + V3_SEPARATOR_1)), {"S15": 1}, ()),
    ("V3-S16-short-separator", "good-v3.md with a Gate checks table whose separator row has one cell under a header of two",
     changed_3((V3_GATE, V3_GATE_TABLE.replace("|---|---|\n", V3_SEPARATOR_1))), {"S16": 1}, ()),
    ("V3-S17-short-separator", "good-v3.md with the Baseline table's separator row of one cell under a header of three",
     changed_3((V3_BASELINE_TABLE, V3_BASELINE_TABLE.replace("|---|---|---|\n", V3_SEPARATOR_1))), {"S17": 1}, ()),
    ("V3-S16-prose-after-table", "good-v3.md with a Gate checks table followed by a line of prose",
     changed_3((V3_GATE, V3_GATE_TABLE + V3_PROSE)), {"S16": 1}, ()),
    ("V3-S17-prose-after-table", "good-v3.md with its Baseline table followed by a line of prose",
     changed_3((V3_P2_ROW, V3_P2_ROW + V3_PROSE)), {"S17": 1}, ()),
    ("V3-S16-none-no-spaces", "good-v3.md with its Gate checks line written «none—<why>», no space beside the dash",
     changed_3((V3_GATE, V3_GATE.replace("none — ", "none—"))), {"S16": 1}, ()),
    ("V3-S17-duplicate-without-proof", "good-v3.md without its Proof subsection and with its Baseline row of P1 written twice",
     changed_3((V3_PROOF, ""), (V3_P1_ROW, V3_P1_ROW + V3_P1_ROW)), {"S15": 1, "S17": 1}, ("names P1 2 times",)),
    ("V3-S15-proof-suffix", "good-v3.md with its «### Proof» heading written «### Proof draft»",
     changed_3(("### Proof\n", "### Proof draft\n")), {"S15": 1}, ()),
    ("V3-S16-gate-suffix", "good-v3.md with its «### Gate checks» heading written «### Gate checks draft»",
     changed_3(("### Gate checks\n", "### Gate checks draft\n")), {"S16": 1}, ()),
    ("V3-S15-range", "good-v3.md with a numbered DONE WHEN line naming «P2-P99», P99 absent from the Proof table",
     changed_3(("exits 0: P2.\n", "exits 0: P2-P99.\n")), {"S15": 1}, ("names P99, which the Proof table does not hold",)),
    ("V3-S20-stray-tick", "good-v3.md with its ruling's checked span closed by two backticks after one opening",
     changed_3((V3_CHECKED, "checked: `tools/x.py:2``")), {"S20": 1}, ("A9",)),
    ("V3-S20-bare-id", "good-v3.md with a line «- A9» alone after its ruling A9",
     GOOD_V3 + "- A9\n", {"S20": 2}, ("the ruling A9 is not", "the ruling id A9 is used twice")),
    # Lane 980, verify round 2: each case below passed before its fix.
    ("V3-S10-baseline-suffix", "good-v3.md with its «### Baseline» heading written «### Baseline draft»",
     changed_3(("### Baseline\n", "### Baseline draft\n")), {"S10": 2}, ("Baseline draft",)),
    ("V3-S20-weighed-glued", "good-v3.md with a ruling whose «weighed:» touches its inline code, no space between",
     GOOD_V3 + V3_RULINGS + "- A1 kept — weighed:`dropping it` — checked: none — no code\n", {"S20": 1}, ("A1",)),
    ("V3-S20-checked-glued", "good-v3.md with a ruling whose «checked:» touches its inline code, no space between",
     GOOD_V3 + V3_RULINGS + "- A1 kept — weighed: x — checked:`tools/x.py:2`\n", {"S20": 1}, ("A1",)),
    # Lane 980, verify round 3: each case below passed, or failed another way, before its fix.
    ("V1-escaped-backslash-marker", "good-v1.md with two backslashes before a backticked clarification marker, read as the baseline reads it",
     changed((V1_GOAL_END, V1_GOAL_END[:-1] + " " + ESCAPED_MARKER + "\n")), {"S3": 1}, ()),
    ("V2-escaped-backslash-marker", "good.md with two backslashes before a backticked clarification marker, read as the baseline reads it",
     changed_2((V1_GOAL_END, V1_GOAL_END[:-1] + " " + ESCAPED_MARKER + "\n")), {"S3": 1}, ()),
    ("V3-S20-tab-weighed", "good-v3.md with a ruling whose «weighed:» holds a tab and spaces alone",
     GOOD_V3 + V3_RULINGS + "- A1 kept — weighed: \t — checked: none — no code\n", {"S20": 1}, ("A1",)),
    ("V3-S15-blank-command", "good-v3.md with a P3 whose Command cell is one inline code span holding one space",
     changed_3((V3_P2_PROOF, V3_P2_PROOF + "| P3 | ` ` | `p3.log` | the line `ok` |\n"),
               (V3_P2_ROW, V3_P2_ROW + "| P3 | not run — the command is new | `SCOUT.md — Baseline` |\n")), {"S15": 1}, ("P3",)),
    # Lane 980, verify round 4 and its hunt: each case below passed, or failed another way, before Claude's fix after the fourth round.
    ("V3-S19-comment-between-spans", "good-v3.md with an Assert cell holding an escaped backslash, a span holding «<!--», the word «works» and a span holding «-->»",
     changed_3((V3_SECOND_TEST, V3_SECOND_TEST.replace("`exit 0` |", "\\\\`<!--` works `-->` |"))), {"S19": 1}, ("works",)),
    ("V3-S20-weighed-twice", "good-v3.md with a ruling whose first «weighed:» holds only the second «weighed:» label",
     GOOD_V3 + V3_RULINGS + "- A1 kept — weighed: — weighed: — checked: none — no code\n", {"S20": 1}, ("A1",)),
    ("V3-S15-second-header", "good-v3.md with a second Proof header and separator row after P2, in the same table",
     changed_3((V3_P2_PROOF, V3_P2_PROOF + V3_PROOF_HEAD + V3_SEPARATOR_4)), {"S15": 1}, ()),
    ("V3-S15-indented-table", "good-v3.md with its four Proof table lines indented by four spaces, a code block in Markdown",
     changed_3((V3_PROOF, V3_PROOF.replace("\n|", "\n    |"))), {"S15": 1}, ()),
]
for name, what, text, want, words in REFUSED_3:
    result = run(put(f"{name}.md", text))
    got = codes(result.stdout)
    report(f"SC3 {name} ({what}): exit 1 with {want} alone",
           result.returncode == 1 and got == want and all(word in result.stdout for word in words)
           and all(result.stdout.count(tag) == 1 for tag in words if tag in V3_TAGS),
           f"exit {result.returncode}, codes {got}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

v3_lf, v3_crlf = run(put("ok-v3-lf.md", GOOD_V3)), run(put("ok-v3-crlf.md", GOOD_V3, newline="\r\n"))
report("SC3 V3-ok good-v3.md with LF and with CRLF: exit 0 and «spec-check: 0 failure(s)»",
       all(r.returncode == 0 and "spec-check: 0 failure(s)" in r.stdout for r in (v3_lf, v3_crlf)),
       {name: (r.returncode, r.stdout.strip()[:200]) for name, r in (("lf", v3_lf), ("crlf", v3_crlf))})

# Lane 980, verify round 0: version-3 specs that must stay exit 0 — a Proof command written as one span of two backticks
# because it holds a backtick, and a «Checkpoint:» example before the first slice, which is no slice's checkpoint.
ACCEPTED_3 = [
    ("V3-ok-double-backticks", "good-v3.md with a P3 whose Command cell is one span of two backticks holding a backtick",
     changed_3((V3_P2_PROOF, V3_P2_PROOF + "| P3 | `` echo `ok` `` | `p3.log` | the line `ok` |\n"),
               (V3_P2_ROW, V3_P2_ROW + "| P3 | not run — the command is new | `SCOUT.md — Baseline` |\n"))),
    ("V3-ok-checkpoint-example", "good-v3.md with a «Checkpoint:» example line before its first slice",
     changed_3(("## REQUIREMENTS\n\n", "## REQUIREMENTS\nEach slice ends with a line like this one:\nCheckpoint: `echo example`\n\n"))),
    # Lane 980, verify round 1: each case below exited 1 before its fix.
    ("V3-ok-double-backtick-log", "good-v3.md with P1's Log cell written as one span of two backticks",
     changed_3(("| `p1.log` |", "| ``p1.log`` |"))),
    ("V3-ok-double-backtick-checkpoint", "good-v3.md whose slice 2 Checkpoint and P2 Command are the same span of two backticks holding a backtick",
     changed_3(("Checkpoint: " + V3_P2_COMMAND, "Checkpoint: " + V3_TICKED_COMMAND),
               ("| P2 | " + V3_P2_COMMAND, "| P2 | " + V3_TICKED_COMMAND))),
    ("V3-ok-double-backtick-citation", "good-v3.md with its ruling's checked span written with two backticks on each side",
     changed_3((V3_CHECKED, "checked: ``tools/x.py:2``"))),
    # Lane 980, verify round 2: each case below exited 1 before its fix.
    ("V3-ok-symbolic-weighed", "good-v3.md with a ruling whose «weighed:» names its other option as inline code alone",
     GOOD_V3 + V3_RULINGS + "- A1 kept — weighed: `&&` — checked: none — a syntax choice\n"),
    ("V3-ok-escaped-backslash", "good-v3.md with an Assert cell whose «works» stands in a code span after an escaped backslash",
     changed_3((V3_SECOND_TEST, V3_SECOND_TEST.replace("`exit 0` |", "`exit 0` and \\\\`works` |")))),
    # Lane 980, verify round 3: each case below exited 1 before its fix.
    ("V3-ok-escaped-tick-span", "good-v3.md with an Assert cell whose «works» stands in the code span the second of two backticks opens, the first escaped",
     changed_3((V3_SECOND_TEST, V3_SECOND_TEST.replace("`exit 0` |", "`exit 0` and \\``works` |")))),
    ("V3-ok-checked-in-prose", "good-v3.md with a ruling that writes «checked:» in its prose before its «weighed:» and its «checked:» field",
     GOOD_V3 + V3_RULINGS + "- A1 kept as checked: before — weighed: keeping it — checked: none — no code\n"),
    # Lane 980, the hunt of round 4: exited 1 before Claude's fix after the fourth round.
    ("V3-ok-level-one-heading", "good-v3.md with a «# Appendix» heading and a «- Notes» bullet after its AMENDMENTS",
     GOOD_V3 + "\n# Appendix\n- Notes\n"),
]
for name, what, text in ACCEPTED_3:
    result = run(put(f"{name}.md", text))
    report(f"SC3 {name} ({what}): exit 0 and «spec-check: 0 failure(s)»",
           result.returncode == 0 and "spec-check: 0 failure(s)" in result.stdout,
           f"exit {result.returncode}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

# Lane 980, verify round 0 (A18): «### Proof», «### Gate checks» and «### Baseline» are a section's frame in a version-3
# spec only; a version-2 spec reads them as the checker before version 3 did — content, not frame.
GOOD_DONE = GOOD[GOOD.index("## DONE WHEN\n"):GOOD.index("## RULES\n")]
GOOD_CONTEXT = GOOD[GOOD.index("## CONTEXT\n"):GOOD.index("## REQUIREMENTS\n")]
LEGACY_FRAMES = [
    ("V2-frames-done", "good.md with its DONE WHEN holding only «### Proof» and «### Gate checks»",
     changed_2((GOOD_DONE, "## DONE WHEN\n### Proof\n\n### Gate checks\n\n")), 0, {}),
    ("V2-frames-context", "good.md with its CONTEXT holding only «### Baseline»",
     changed_2((GOOD_CONTEXT, "## CONTEXT\n### Baseline\n\n")), 1, {"S10": 8}),
]
for name, what, text, exit_code, want in LEGACY_FRAMES:
    result = run(put(f"{name}.md", text))
    got = codes(result.stdout)
    report(f"SC3 {name} ({what}): exit {exit_code} with {want or 'no failure'}, no S2",
           result.returncode == exit_code and got == want,
           f"exit {result.returncode}, codes {got}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

plain_v1 = run(put("ok-v1-plain.md", GOOD_V1))
odd_markers = [run(put(f"ok-v1-marker-{k}.md", changed(("\n## STORY\n", f"\n<!-- spec-template: {spelling} -->\n\n## STORY\n"))))
               for k, spelling in enumerate(("02", "+2"))]
report("SC3 V1-noncanonical-marker good-v1.md and two copies with a marker spelling its number «02» and «+2»: exit 0, the copies' output equal to the unmarked one's",
       plain_v1.returncode == 0 and all(r.returncode == 0 and r.stdout == plain_v1.stdout for r in odd_markers),
       {"plain": plain_v1.stdout.strip()[:100], "odd": [(r.returncode, r.stdout.strip()[:100]) for r in odd_markers]})

# Lane 980, verify round 2: the marker's reader returns the version as a number (R1) — 1 with no marker, the marker's number
# otherwise, a number past int()'s limit for digits included — and it returned the digits as text before its fix.
sys.dont_write_bytecode = True   # loading the kit's module leaves no __pycache__ in the kit
loader = importlib.util.spec_from_file_location("spec_check_under_check", checker)
spec_check = importlib.util.module_from_spec(loader)
loader.loader.exec_module(spec_check)
read_versions = [spec_check.template_version(head + ["## STORY"])
                 for head in ([], ["<!-- spec-template: 2 -->"], ["<!-- spec-template: 3 -->"], [f"<!-- spec-template: {V3_HUGE} -->"])]
# The number of 5000 digits is built through decimal and compared, never printed: str() and int() refuse more than 4300.
report("SC3 V3-version-number (no marker, the markers 2 and 3, and one of 5000 digits): the numbers 1, 2, 3 and that number, each an int",
       read_versions == [1, 2, 3, int(decimal.Decimal(V3_HUGE))] and all(type(version) is int for version in read_versions),
       [type(version).__name__ for version in read_versions] + read_versions[:3])


# The excerpt file with CRLF line ends and trailing spaces and tabs: a copy of lane_spec.py in a scratch tree of its own
# reads it there, since the repository's root is the folder three levels above the checker (Lane 706, a work item).
crlf_root = os.path.join(work, "crlf-root")
os.makedirs(os.path.join(crlf_root, *os.path.dirname(EXCERPT_FILE).split("/")))
os.makedirs(os.path.join(crlf_root, ".factory", "tools", "factory"))
shutil.copy(checker, os.path.join(crlf_root, ".factory", "tools", "factory", "lane_spec.py"))
committed = text_of(os.path.join(fixtures, "excerpt.txt")).split("\n")
io.open(os.path.join(crlf_root, *EXCERPT_FILE.split("/")), "w", encoding="utf-8", newline="\r\n").write(
    "\n".join(line + (" \t " if line else "") for line in committed))
result = run(put("ok-S11-crlf-and-trailing-spaces.md", GOOD), by=os.path.join(crlf_root, ".factory", "tools", "factory", "lane_spec.py"))
report("SC3 S11-crlf-and-trailing-spaces (the excerpt file written with CRLF line ends and trailing spaces and tabs on every line): exit 0",
       result.returncode == 0 and "spec-check: 0 failure(s)" in result.stdout,
       f"exit {result.returncode}: {result.stdout.strip()[:300]}{result.stderr.strip()[:200]}")

# ---- SC-root: --root names the checkout the excerpts are read from — a spec whose excerpt equals the gate's file
# and not the primary's passes with the gate as root and fails without it; the spec lies outside the root.
root_dir = os.path.join(work, "root-case")
gate_file = os.path.join(root_dir, "gate", *EXCERPT_FILE.split("/"))
os.makedirs(os.path.dirname(gate_file))
os.makedirs(os.path.join(root_dir, "lane"))
gate_lines = text_of(os.path.join(fixtures, "excerpt.txt")).replace("first line of the excerpt", "first line of the gate excerpt").replace("second line of the excerpt", "second line of the gate excerpt")
io.open(gate_file, "w", encoding="utf-8", newline="\n").write(gate_lines)
root_spec = os.path.join(root_dir, "lane", "SPEC.md")
io.open(root_spec, "w", encoding="utf-8", newline="\n").write(
    GOOD.replace("first line of the excerpt", "first line of the gate excerpt").replace("second line of the excerpt", "second line of the gate excerpt"))
without_root = run(root_spec)
with_root = run("--root", os.path.join(root_dir, "gate"), root_spec)
report("SC-root a spec whose excerpt matches only the gate's file: exit 1 with an S11 mismatch without --root, exit 0 with --root <gate>",
       without_root.returncode == 1 and "FAIL S11 " in without_root.stdout and with_root.returncode == 0 and "spec-check: 0 failure(s)" in with_root.stdout,
       f"without {without_root.returncode}: {without_root.stdout.strip()[:200]} / with {with_root.returncode}: {with_root.stdout.strip()[:200]}{with_root.stderr.strip()[:200]}")

# ---- SC4: usage, a root that is not there and a file that cannot be read
USAGE_LINE = "usage: python -I lane_spec.py [--root <dir>] <SPEC.md>\n"
good_spec = accepted["good.md (LF)"]
a_file = os.path.join(work, "a-file-not-a-folder")
io.open(a_file, "w").write("x")
cases = {
    "no argument": (run(), USAGE_LINE),
    "two arguments": (run(good_spec, accepted["good-min.md (LF)"]), USAGE_LINE),
    "--root with no value": (run("--root"), USAGE_LINE),
    "a file that is not there": (run(os.path.join(work, "no-such-spec.md")), None),
    "--root with an empty value": (run("--root", "", good_spec), "no such root: \n"),
    "--root a missing child": (run("--root", os.path.join(work, "no-such-root"), good_spec), "no such root: " + os.path.join(work, "no-such-root") + "\n"),
    "--root an existing file": (run("--root", a_file, good_spec), "no such root: " + a_file + "\n"),
}
report("SC4 no argument, two arguments, --root with no value or a root that is not a folder, and a file that is not there: exit 2 each, with no «spec-check:» line and the exact reason on stderr",
       all(r.returncode == 2 and "spec-check:" not in r.stdout and (r.stderr == want if want is not None else bool(r.stderr.strip())) for r, want in cases.values()),
       {name: (r.returncode, r.stdout.strip()[:60], r.stderr[:100]) for name, (r, want) in cases.items()})

print("spec-check check:", "FAIL" if failed else "PASS", f"({failed} failed)")
sys.exit(1 if failed else 0)
