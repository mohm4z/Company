import decimal, io, os, re, sys
sys.dont_write_bytecode = True   # the kit is loaded from source: no __pycache__ is left in it
# lane_spec.py [--root <dir>] <SPEC.md> — the shape of a lane's plan (CLAUDE.md «The pipeline», the plan; the template is
# .claude/skills/spec-feature/SPEC_TEMPLATE.md), checked by `factory spec-check --kind lane` before the argue and before
# the coder is launched (launcher.launch). Python 3 standard library only; run with -I. The lane numbers in the comments
# below name the failures each rule came from; they are kept as the record of why.
# The file is read as UTF-8 with or without a byte-order mark, with LF or CRLF line ends. Fenced code blocks and HTML
# comments are blanked before every check, in one pass in which whichever opens first owns the text that follows and an
# inline code span — of one backtick or of several — owns the delimiters it holds; the spans themselves are blanked
# before S3 and S5 alone; S4's numbering and S8's table read the line as it is, so a backticked test name stays. A
# section is the text from its «## » heading to the next «## » heading; text before the first of the eleven headings
# belongs to no section and the section-scoped checks do not read it
# (S3 reads the whole file).
# One line per failure, «FAIL <code> <detail>», then «spec-check: <k> failure(s)»; exit 0 with no failure, 1 with any,
# 2 for usage (not exactly one argument) or a file it cannot read.
# The codes: S1 one of the eleven headings missing, more than once, or out of order · S2 a section empty · S3 a
# «[NEEDS CLARIFICATION» marker left in plain text · S4 the requirement ids are not R1…Rn with each number once, or a
# requirement is unnumbered · S5 a word that stands in for a number, in REQUIREMENTS or DONE WHEN · S6 STORY without its
# date or its AC lines · S7 CLARIFICATIONS in neither of its two forms · S8 the COVERAGE table — a requirement with no row, a
# row of no requirement, a criterion STORY declares that no row carries, a proof that names no test and is no complete
# «UNVERIFIED — <check> — <why> — <what stands in>» entry · S9 the slices — more than six requirement numbers with no
# «### Slice <k>» heading, slice numbers with a gap, a requirement before the first slice, a slice with no requirement, and a
# slice that does not hold exactly one «Checkpoint: `<one command>`» line · S10 the CONTEXT section — its seven
# subheadings not each once and in order, a subheading without a line of its form or with a «none —» line that is not its
# only one or has no why, a location that is not new without its excerpt, and «Current code» holding a malformed anchor,
# an anchor without its fenced block, a block without its anchor or any other text · S11 an excerpt of «Current code»
# that is not lines a to b of its file, read from the repository's root (Lane 706, a work item) · S12 the Tests table of
# COVERAGE — its header not exactly once, a row without 4 cells or whose Test cell is not one backticked name, a test the
# Proof cells name with no row or with two, a row whose test no Proof names, an Arrange, Act or Assert cell empty or only
# «—» and «-», an Assert cell with no inline code · S13 the six edge-case tags of CONTEXT's Edge cases — a tag that begins
# no answered row's Case cell, a row whose Expected cell starts with «n/a» without a reason after «n/a — » (Lane 752,
# a work item, 2145). S12 and S13 run only on a spec whose marker line names version 2 or 3 (template_version): a spec written
# before them keeps today's output byte for byte. Version 3 (Lane 980, a work item) adds S13's five more tags and: S14 a marker
# naming a version the checker does not know (the one failure then, no other check) · S15 DONE WHEN's «### Proof» table of
# exact commands and logs, its numbered conditions and the slices' Checkpoint lines against it · S16 «### Gate checks» · S17
# CONTEXT's «### Baseline» against the Proof ids · S18 FILES as a tagged touch list that holds every path Locations names ·
# S19 an Assert cell with a word that asserts nothing · S20 every ruling under «## AMENDMENTS» with its «weighed:» and
# «checked:». A section S2 finds empty is never read by S14 to S20, nor, in version 3, by S6, S7 and S8, so the unfilled
# template fails S2 alone. In version 3 a slice's Checkpoint, like a Proof Command cell, may be one span of any run of
# backticks, and S9 reads it so.
sys.stdout.reconfigure(encoding="utf-8")

SECTIONS = ("STORY", "CLARIFICATIONS", "GOAL", "FILES", "CONTEXT", "REQUIREMENTS", "COVERAGE", "REUSE", "DELETED", "DONE WHEN", "RULES")

# The words a requirement may not stand on: each is matched case-insensitively, as a whole token — not touching a letter,
# a digit, «_» or «-» on either side, so «fast-forward» and a backticked identifier that holds one are not hits.
VAGUE = ("visible", "fast", "quick", "quickly", "clearly", "properly", "appropriate", "appropriately", "reasonable",
         "reasonably", "intuitive", "user-friendly", "robust", "seamless", "seamlessly", "any width", "as needed", "etc")

MARKER = "[NEEDS CLARIFICATION"
DATE = re.compile(r"\b\d{4}-\d{2}-\d{2}\b")
AC_LINE = re.compile(r"^AC(\d+)\. ")
REQUIREMENT = re.compile(r"^R(\d+)([a-z])?\.")
COVERAGE_HEADER = "| R | Criterion | Proof |"
# A table row is split on its unescaped pipes alone: a cell may hold «\|», which is the pipe itself (lane 600, 2026-11-13:
# an escaped pipe inside a backticked test name cut the name in two and S8 refused a sound row).
CELL_SPLIT = re.compile(r"(?<!\\)\|")
ID_CELL = re.compile(r"^R\d+[a-z]?$")
AC_CELL = re.compile(r"^AC\d+$")
TEST_NAME = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)+$")
BACKTICKED = re.compile(r"`([^`]+)`")
UNVERIFIED = "UNVERIFIED — "
DASH = "—"
# An UNVERIFIED entry opens here: the word, a space and the dash, followed by white space or the end of the cell.
ENTRY = re.compile("UNVERIFIED(?= " + DASH + r"(?:\s|$))")
# A fence carries at most three leading spaces, as Markdown has it: four indent a code block instead, and «    ~~~» was read
# as a fence that blanked everything to the next indented run and hid a plain-text marker between them (lane 600,
# 2026-11-13, Sol's hunt).
FENCE_OPEN = re.compile(r"^ {0,3}(`{3,}|~{3,})")
# A fence opens on a run of three or more backticks or of three or more tildes, and closes only on a line that is a run of the
# same character, at least as long as the one that opened it, and nothing else, as Markdown has it: a «```» line inside a block
# opened with «````» closed it, and the next «````» opened a block that ran to the end of the file and hid a marker standing
# after it; a «```» line inside a «~~~» block did the same while only backticks were read as a fence (lane 600, 2026-11-13).
FENCE_CLOSE = re.compile(r"^ {0,3}(`{3,}|~{3,})[ \t]*$")
COMMENT_OPEN, COMMENT_CLOSE = "<!--", "-->"
SLICE = re.compile(r"^### Slice (\d+)\b")
# R10's whole heading: the number, the dash and a name. A heading is found by SLICE and must then be this one, so a
# «### Slice 1» with no name is named as the failure it is instead of passing unseen (lane 600, 2026-11-13, Sol's hunt).
SLICE_WHOLE = re.compile("^### Slice (\\d+) " + DASH + r" (\S.*)$")
# The command holds a character that is not white space: «Checkpoint: `   `» named no command and passed (lane 600,
# 2026-11-13, Sol's hunt).
CHECKPOINT = re.compile(r"^Checkpoint: *`[^`]*[^\s`][^`]*`\s*$")
SLICE_FROM = 6   # more than this many requirement numbers must be grouped in slices (the lead, 2026-11-13: «أكثر من 6»)
UNNUMBERED = re.compile(r"^(- |\* |\d+\. )")
# CONTEXT (Lane 706, a work item): the facts the coder starts from, in seven subheadings, each once and in this order; the
# last five may each hold exactly one line «none — <why>» instead. The repository's root, which an excerpt's path is read
# from, is the folder two levels above this file, so a copy of the kit run in a scratch tree reads that tree's files.
CONTEXT_PARTS = ("Locations", "Current code", "Signatures", "Reuse signatures", "Pattern", "Edge cases", "Do not")
# Version 3 (Lane 980) adds an eighth subheading, last; a version 1 or 2 spec that writes it fails S10 as any other stranger.
CONTEXT_PARTS_3 = CONTEXT_PARTS + ("Baseline",)
COUNT_WORDS = {len(CONTEXT_PARTS): "seven", len(CONTEXT_PARTS_3): "eight"}
# Baseline's «none — <why>» is S17's to read, with its table.
MAY_BE_NONE = CONTEXT_PARTS[2:]
# DONE WHEN's two subsections (version 3) and, with CONTEXT's, the «### » lines that are a section's frame and no content:
# version 3's three new ones only in a version-3 spec, so a version 1 or 2 spec reads them as content, as it always did.
DONE_PARTS = ("Proof", "Gate checks")
FRAMES = {"CONTEXT": CONTEXT_PARTS}
FRAMES_3 = {"CONTEXT": CONTEXT_PARTS_3, "DONE WHEN": DONE_PARTS}
# A template-2 spec answers its Edge cases with the six tags: «none — <why>» no longer stands for the table.
NEVER_NONE_IN_TEMPLATE_2 = ("Edge cases",)
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))   # the product's root (<root>/.factory/tools/factory)
SUBHEADING = "### "
NONE_LINE = re.compile("^none\\s*" + DASH + "(.*)$")
LOCATION = re.compile(r"^- `([^`]+?):(\d+)(?:-(\d+))?` " + DASH + r" \S")
NEW_LOCATION = re.compile(r"^- `[^`]+` \(new\) " + DASH + r" \S")
ANCHOR = re.compile(r"^`([^`]+?):(\d+)-(\d+)`$")
REUSE_LINE = re.compile(r"^- `[^`]+` " + DASH + r" `[^`]+:\d+`")
PATTERN_LINE = re.compile(r"^- `[^`]+:\d+-\d+` " + DASH + r" \S")
DO_NOT_LINE = re.compile(r"^- \S")
EDGE_HEADER = "| Case | Input | Expected | Test |"
EDGE_CELLS = 4
# Templates 2 and 3 (Lanes 752, 980): the marker line a spec carries before its first «## » line (its number is written
# without a sign or a leading zero, so «02» and «+2» are no marker), the table of its tests and the cases every spec answers.
SPEC_MARKER = re.compile(r"^<!-- spec-template: ([1-9][0-9]*) -->$")
# The versions the checker knows. A marker's number is read and printed through decimal, never by int() or str() on its
# digits, which refuse a number of more than 4300 digits.
KNOWN_VERSIONS = (1, 2, 3)
TESTS_HEADER = "| Test | Arrange | Act | Assert |"
TESTS_CELLS = 4
EDGE_TAGS_2 = ("[empty]", "[blank]", "[unset]", "[too large]", "[second caller]", "[exists]")
EDGE_TAGS_BY_VERSION = {2: EDGE_TAGS_2,
                        3: EDGE_TAGS_2 + ("[concurrent]", "[cancelled]", "[fails midway]", "[resumed]", "[stale]")}
# Version 3: DONE WHEN's Proof and Gate checks tables, CONTEXT's Baseline table, FILES' tags and the words an Assert cell may
# not stand on.
PROOF_HEADER = "| Proof | Command | Log | Expected line |"
PROOF_CELLS = 4
GATE_HEADER = "| Gate check | Why the lane cannot run it |"
GATE_CELLS = 2
BASELINE_HEADER = "| Proof | At baseline | Source |"
BASELINE_CELLS = 3
PROOF_ID = re.compile(r"^P([1-9][0-9]*)$")
# A P id named anywhere in a line: a hyphen hides none, so «P2-P99» names P2 and P99.
PROOF_MENTION = re.compile(r"(?<!\w)P[0-9]+(?!\w)")
NUMBERED = re.compile(r"^\d+\. ")
# A cell that is exactly one inline code span: a run of backticks, the content, the same run — a span of two backticks may
# hold a backtick, as Markdown has it.
SOLE_SPAN = re.compile(r"^(`+)(?!`)(.*?)(?<!`)\1$")
# A separator row of a table: every cell dashes with an optional colon at either end.
SEPARATOR_CELL = re.compile(r"^:?-+:?$")
# A table row of version 3's subsections: «|» after at most three spaces; four make an indented code block in Markdown.
TABLE_ROW = re.compile(r" {0,3}\|")
LOG_SUFFIX = ".log"
# A «Checkpoint:» line's rest, which version 3 reads as one inline code span (span_content), as it reads a Command cell.
CHECKPOINT_COMMAND = re.compile(r"^Checkpoint: *(\S.*?)\s*$")
# Version 3's three new subheadings are matched whole: «### Proof draft» is no «### Proof», «### Baseline draft» no
# «### Baseline»; the seven of CONTEXT keep the reading of heading_name, as before version 3.
EXACT_PARTS = DONE_PARTS + ("Baseline",)
# Version 3's «none — <why>»: one space on each side of the dash, then the why.
NONE_ANSWER = re.compile("^none " + DASH + r" \S")
FILES_TAGS = ("code", "test", "guard", "registration", "fake", "fixture", "doc", "prompt")
FILES_BULLET = re.compile(r"^- `([^`]+)`( \(new\))? " + DASH + r" \[(?:" + "|".join(FILES_TAGS) + r")\] " + DASH + r" \S")
FILES_PATH = re.compile(r"^- `([^`]+)`")
FILES_CLOSING = "Every other file is hands-off"
EXCEPT_WORD = re.compile(r"\bexcept\b", re.IGNORECASE)
# The path a Locations line names — its first backticked part before «:» — with or without the reason after it.
LOCATED_PATH = re.compile(r"^- `([^`:]+)")
ASSERT_WORDS = ("works", "correct", "correctly", "properly", "valid", "succeeds", "fine", "expected")
# Whole words: a hyphen joins no word to the next, so «expected-count» holds «expected».
ASSERT_PATTERNS = tuple((word, re.compile(r"(?<!\w)" + word + r"(?!\w)", re.IGNORECASE)) for word in ASSERT_WORDS)
AMENDMENTS = "## AMENDMENTS"
# A ruling's id: «- A<digits>» not followed by a letter or a digit, so a bare «- A9» or «- A9:» is named by its id; a sound
# ruling goes on with a space.
RULING = re.compile(r"^- A(\d+)(?!\w)")
# A ruling's two labels, found in its text with the inline code blanked, each standing as a word of its own.
WEIGHED_LABEL = re.compile(r"(?<![\w`])weighed: ")
CHECKED_LABEL = re.compile(r"(?<![\w`])checked: ")
CHECKED_NONE = re.compile("none " + DASH + r" \S")
# What counts as a «weighed:» field's text: any character but white space — a tab included — and the dash.
WEIGHED_TEXT = re.compile(r"[^\s" + DASH + "]")
# What a «checked:» span holds: «<path>:<line>» or «<path>:<a>-<b>».
CITATION = re.compile(r"^(.+?):\d+(?:-\d+)?$")
NOT_APPLICABLE = "n/a"
NA_ANSWER = re.compile("^" + NOT_APPLICABLE + " " + DASH + r" \S")
TEST_CELL = re.compile(r"^`([^`]+)`$")
# What S11 strips from the end of each line before it compares an excerpt with its file.
TRAILING = " \t\r"
QA_LINE = re.compile(r"^- \d{4}-\d{2}-\d{2} Q: .+ → A: .+$")
# The boundary counts a letter of any script, not Latin's alone: a spec of Project's writes Arabic beside English, and «éfast»
# and «سfast» were read as the word «fast» standing on its own (lane 600, 2026-11-13, Sol's hunt). «\w» is Unicode in
# Python 3 and already holds the underscore.
VAGUE_PATTERNS = tuple((word, re.compile(r"(?<![\w-])" + re.escape(word) + r"(?![\w-])", re.IGNORECASE))
                       for word in VAGUE)


def closes(lines, position, column):
    """Whether «-->» stands at or after that line and column: a «<!--» with no closer after it opens no comment."""
    return COMMENT_CLOSE in lines[position][column:] or any(COMMENT_CLOSE in line for line in lines[position + 1:])


def span_at(text, cursor, stop):
    """The first inline code span (SPAN, below) that opens at or after the cursor and before the end of its line, or None:
    the spans this pass reads are the ones S3 and S5 read, so a delimiter a span holds is never read as one."""
    found = SPAN.search(text, cursor)
    return (found.start(), found.end()) if found and found.start() < stop else None


def span_in_line(line, cursor, offset):
    """Version 3: the first inline code span inline_code reads in the line from the cursor on, as (start, end) in the text
    whose line starts at offset, or None. The comment pass reads spans as S19 and S20 do, so an escaped backslash, a span
    holding «<!--», a word and a span holding «-->» are two spans and a word, never a comment hiding the word (lane 980,
    2026-12-01, the verify of round 4)."""
    spans = inline_code(line[cursor:])
    if not spans:
        return None
    first = min(spans)
    return offset + cursor + first, offset + cursor + spans[first]


def blank_code_and_comments(text, version=1):
    """Every fenced code block, its fences included, and every HTML comment blanked, whichever opens first owning the text
    that follows: a «```» line inside a comment opens no fence (lane 600, 2026-11-13: it blanked the rest of the file and
    hid a marker standing after the comment), a «<!--» inside a fenced block opens no comment, and a «<!--» or a «-->»
    inside an inline code span is text of the span and no delimiter (lane 600, 2026-11-13: a «<!--» named in backticks
    opened a comment that hid a plain-text marker as far as a «-->» named in backticks further down). A block closes only
    on a run of the character that opened it, at least as long as that one, with nothing after it but white space, as
    Markdown has it. A «<!--» with no «-->» after it is ordinary text, so it hides nothing; an unclosed fence runs to the
    end of the file, as a fenced block does in Markdown. The line count never changes and no line but a fenced one loses a
    column, so one line number means the same line in every copy of the text. Version 3 reads its spans with inline_code
    (span_in_line), versions 1 and 2 with SPAN (span_at), so their output stays as it was."""
    lines = text.split("\n")
    starts, offset = [], 0
    for line in lines:
        starts.append(offset)
        offset += len(line) + 1
    out, fence, commented, span_ends = [], None, False, None
    for position, line in enumerate(lines):
        if span_ends is not None and span_ends[0] > position:
            out.append(line)                     # a code span that opened earlier owns this whole line
            continue
        if fence:
            out.append("")
            closer = FENCE_CLOSE.match(line)
            if closer and closer.group(1)[0] == fence[0] and len(closer.group(1)) >= fence[1]:
                fence = None
            continue
        kept, cursor = [], 0
        if span_ends is not None:
            cursor = span_ends[1]                # the span ends on this line; what it covers stays as it is
            kept.append(line[:cursor])
            span_ends = None
        elif not commented:
            opener = FENCE_OPEN.match(line)
            # A backtick fence's info string holds no backtick (CommonMark), so a line that opens with a run of backticks
            # and names another one later is an inline code span, not a fence: «```example``` and a word» opened a block
            # that ran to the end of the file and hid every heading after it (lane 600, 2026-11-13, Sol's hunt). A tilde
            # fence's info string may hold a backtick, so only the backtick run is refused this way.
            if opener and opener.group(1)[0] == "`" and "`" in line[opener.end():]:
                opener = None
            if opener:
                fence = (opener.group(1)[0], len(opener.group(1)))
                out.append("")
                continue
        while cursor < len(line):
            if commented:
                end = line.find(COMMENT_CLOSE, cursor)
                if end < 0:
                    kept.append(" " * (len(line) - cursor))
                    cursor = len(line)
                else:
                    kept.append(" " * (end + len(COMMENT_CLOSE) - cursor))
                    cursor = end + len(COMMENT_CLOSE)
                    commented = False
            else:
                start = line.find(COMMENT_OPEN, cursor)
                opens_at = starts[position] + cursor
                if "`" not in line[cursor:]:
                    span = None
                elif version == 3:
                    span = span_in_line(line, cursor, starts[position])
                else:
                    span = span_at(text, opens_at, starts[position] + len(line))
                if span is not None and (start < 0 or span[0] - starts[position] < start):
                    stop = span[1]
                    if stop <= starts[position] + len(line):
                        kept.append(line[cursor:stop - starts[position]])
                        cursor = stop - starts[position]
                    else:
                        kept.append(line[cursor:])
                        cursor = len(line)
                        ends_on = text.count("\n", 0, stop)
                        span_ends = (ends_on, stop - starts[ends_on])
                elif start < 0 or not closes(lines, position, start + len(COMMENT_OPEN)):
                    kept.append(line[cursor:])
                    cursor = len(line)
                else:
                    kept.append(line[cursor:start] + " " * len(COMMENT_OPEN))
                    cursor = start + len(COMMENT_OPEN)
                    commented = True
        out.append("".join(kept))
    return "\n".join(out)


def blanked(match):
    """The match with every character but its line ends turned into a space: the text keeps its lines and its columns."""
    return re.sub(r"[^\n]", " ", match.group(0))


# A span or a quotation may be broken across a line, because a spec's paragraphs are hard-wrapped; it may not cross a
# blank line, which ends the paragraph, so an unclosed backtick or guillemet cannot swallow the rest of the file.
WRAPPED = r"(?:[^{0}\n]|\n(?![ \t]*\n))*"
# A code span opens and closes with backtick runs of the same length, so its content is read lazily and may hold a shorter
# run: «``[NEEDS CLARIFICATION: …]``» left its content outside the span while a single backtick was all that closed one
# (lane 600, 2026-11-13), and S3 refused a marker a code span exempts. Each run is whole — no backtick on either side of it —
# so a longer run neither opens nor closes a shorter one: «`[NEEDS CLARIFICATION: …]``» is no span and hides nothing, while
# «`a``…`» is one, as Markdown has it (lane 600, 2026-11-13).
# A backslash-escaped backtick is a backtick of the text and opens or closes nothing, as Markdown has it: «\`» on both sides
# of a marker made a span of it and hid it (lane 600, 2026-11-13, Sol's hunt).
# The backslash guards the OPENING run alone: inside a span a backslash escapes nothing, so «`C:\`» ends where its backtick
# stands, and reading that backslash as an escape left the span open and swallowed a marker after it (lane 600, 2026-11-13,
# Sol's hunt of the fix above — the guard had been put on both runs).
# SPAN stays as it was before version 3, for every version, so a version-1 or version-2 spec keeps its output (GOAL): it
# reads «\\`» as an escaped backtick. Version 3's own checks of one line, S19 and S20, read spans with inline_code below.
SPAN = re.compile(r"(?<![`\\])(`+)(?!`)(?:[^\n]|\n(?![ \t]*\n))*?(?<!`)\1(?!`)")
# What a backslash escapes outside a code span, as Markdown has it: any ASCII punctuation, the backslash and the backtick
# included.
ESCAPABLE = frozenset("!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~")
# A "…" quotation breaks across a line like a «…» one, because a spec's paragraphs are hard-wrapped: a quoted word whose
# quotation broke across a line was read as the requirement's own and refused by S5 (lane 600, 2026-11-13, Sol's hunt).
QUOTE = re.compile("«" + WRAPPED.format("»") + "»" + '|"' + WRAPPED.format('"') + '"')


def blank_spans(text):
    """Every inline code span blanked, so a word beside it keeps its boundaries."""
    return SPAN.sub(blanked, text)


def inline_code(line):
    """Version 3: every inline code span of one line as {start: end}, read left to right as Markdown reads it — outside a
    span a backslash escapes the character after it when that is ESCAPABLE (so «\\\\» is one backslash of the text and
    «\\`» one backtick), inside a span nothing is escaped; a run of backticks opens a span that the next run of the same
    length closes, and a run with no such closer is text. A regular expression cannot see that the backtick after an
    escaped one opens a run (lane 980, 2026-12-01, the verify of round 3: «\\``works`» left «works» outside its span)."""
    spans, i = {}, 0
    while i < len(line):
        if line[i] == "\\" and i + 1 < len(line) and line[i + 1] in ESCAPABLE:
            i += 2
            continue
        if line[i] != "`":
            i += 1
            continue
        run_end = i
        while run_end < len(line) and line[run_end] == "`":
            run_end += 1
        closer = re.compile(r"(?<!`)" + "`" * (run_end - i) + r"(?!`)").search(line, run_end)
        if closer:
            spans[i] = closer.end()
        i = closer.end() if closer else run_end
    return spans


def blank_inline_code(line):
    """Version 3: the line with every span inline_code finds turned into spaces, so its columns stay where they were."""
    for start, end in inline_code(line).items():
        line = line[:start] + " " * (end - start) + line[end:]
    return line


def blank_quotes(text):
    """Every «…» and "…" quotation blanked the same way: a word quoted as a word is not a requirement's own."""
    return QUOTE.sub(blanked, text)


def heading_name(line):
    """The name of the section a «## » line opens, or None when it is none of the eleven: a heading matches when its line is
    «## NAME» or starts with «## NAME » — «## FILES (every other file hands-off)» matches FILES."""
    rest = line[3:].strip()
    return next((name for name in SECTIONS if rest == name or rest.startswith(name + " ")), None)


def sections_of(lines):
    """The order the eleven headings appear in, and each one's first section as a (start, end) line range after its heading."""
    heads = [(i, heading_name(line)) for i, line in enumerate(lines) if line.startswith("## ")]
    ranges = {}
    for k, (i, name) in enumerate(heads):
        end = heads[k + 1][0] if k + 1 < len(heads) else len(lines)
        if name and name not in ranges:
            ranges[name] = (i + 1, end)
    return [name for _, name in heads if name], ranges


def check_headings(order, failures):
    """S1: of the eleven headings, one missing, more than once, or out of order. A «## » heading that is none of the eleven —
    «## AMENDMENTS — …», a preamble of the lane's own — is ignored by this check and by the order it reads."""
    counts = {name: order.count(name) for name in SECTIONS}
    for name in SECTIONS:
        if counts[name] == 0:
            failures.append(f"S1 the heading «## {name}» is missing")
        elif counts[name] > 1:
            failures.append(f"S1 the heading «## {name}» appears {counts[name]} times")
    if all(counts[name] == 1 for name in SECTIONS) and order != list(SECTIONS):
        failures.append("S1 the eleven headings are out of order: " + ", ".join(order))


def part_name(line, names=CONTEXT_PARTS):
    """The subheading of names a «### » line names, matched as heading_name matches a section — a name of EXACT_PARTS only
    alone — or None."""
    rest = line[len(SUBHEADING):].strip()
    return next((name for name in names
                 if rest == name or (name not in EXACT_PARTS and rest.startswith(name + " "))), None)


def is_empty(lines, name, start, end, version=1):
    """A section with nothing in it once the comments, the fenced blocks and the blank lines are gone; CONTEXT's own
    subheadings — and in version 3 DONE WHEN's two (FRAMES_3) — are its frame, not its content, so the unfilled template's
    CONTEXT and DONE WHEN are empty like its other nine. A version 1 or 2 spec reads Baseline, Proof and Gate checks as
    content, as the checker before version 3 did (Lane 980, A18)."""
    frames = FRAMES_3 if version == 3 else FRAMES
    return not any(line.strip() and not (name in frames and line.startswith(SUBHEADING)
                                         and part_name(line, frames[name]))
                   for line in lines[start:end])


def check_empty(lines, ranges, failures, version=1):
    """S2: a section empty once the comments, the fenced blocks and the blank lines are gone. Returns the names of the
    empty sections."""
    empty = set()
    for name in SECTIONS:
        start, end = ranges.get(name, (0, 0))
        if name in ranges and is_empty(lines, name, start, end, version):
            failures.append(f"S2 the section «## {name}» is empty")
            empty.add(name)
    return empty


def check_marker(spanless_lines, failures):
    """S3: an open «[NEEDS CLARIFICATION» marker left in plain text, anywhere in the file — the preamble and the
    amendments included. A mention inside an inline code span, a fenced block or an HTML comment is not one."""
    for i, line in enumerate(spanless_lines, 1):
        if MARKER in line:
            failures.append(f"S3 line {i} holds an open «{MARKER}» marker: {line.strip()[:120]}")


def requirement_ids(lines, span):
    """Every requirement id at the start of a line of REQUIREMENTS, in the order they appear: («R4», 4, None) for a plain
    one and («R4a», 4, "a") for a letter variant."""
    found = []
    for line in lines[span[0]:span[1]]:
        match = REQUIREMENT.match(line)
        if match:
            found.append((match.group(0)[:-1], int(match.group(1)), match.group(2)))
    return found


def story_criteria(lines, span):
    """The AC ids STORY declares, in their order: a line starting «AC<k>. »."""
    return [f"AC{match.group(1)}" for match in (AC_LINE.match(line) for line in lines[span[0]:span[1]]) if match]


def check_requirements(lines, ranges, failures):
    """S4: the requirement ids of REQUIREMENTS, read across the whole section and its slice headings, are not exactly
    R1, R2, … Rn with each number once (a letter variant such as R4a counts with its number); their order of appearance
    is not checked. Or a line of the section starts at column 0 with «- », «* » or «<digits>. » — an unnumbered
    requirement; an indented sub-item is allowed."""
    if "REQUIREMENTS" not in ranges:
        return
    start, end = ranges["REQUIREMENTS"]
    for line in lines[start:end]:
        if not REQUIREMENT.match(line) and UNNUMBERED.match(line):
            failures.append(f"S4 an unnumbered requirement: {line.strip()[:120]}")
    found = requirement_ids(lines, (start, end))
    variants = [(number, letter) for _, number, letter in found if letter]
    plain = [number for _, number, letter in found if not letter]
    if sorted(plain) != list(range(1, len(plain) + 1)):
        failures.append(f"S4 the requirement ids are not R1…R{len(plain)} with each number once: "
                        + ", ".join(f"R{number}" for number in plain))
    seen = set()
    for number, letter in variants:
        if (number, letter) in seen:
            failures.append(f"S4 the requirement id «R{number}{letter}» appears twice")
        seen.add((number, letter))
        if number not in plain:
            failures.append(f"S4 the requirement id «R{number}{letter}» has no «R{number}» of its own")


def check_vague(lines, loose_lines, ranges, failures):
    """S5: in REQUIREMENTS or DONE WHEN, a word of VAGUE outside the inline code spans and the quotations."""
    for name in ("REQUIREMENTS", "DONE WHEN"):
        if name not in ranges:
            continue
        start, end = ranges[name]
        for i in range(start, end):
            for word, pattern in VAGUE_PATTERNS:
                if pattern.search(loose_lines[i]):
                    failures.append(f"S5 «{word}» in «## {name}», line {i + 1}: {lines[i].strip()[:120]}")


def check_story(lines, ranges, failures):
    """S6: STORY holds no date YYYY-MM-DD, or no line starting «AC<k>. »."""
    if "STORY" not in ranges:
        return
    start, end = ranges["STORY"]
    if not DATE.search("\n".join(lines[start:end])):
        failures.append("S6 «## STORY» holds no date YYYY-MM-DD")
    if not any(AC_LINE.match(line) for line in lines[start:end]):
        failures.append("S6 «## STORY» holds no line starting «AC<k>. »")


def check_clarifications(lines, ranges, failures):
    """S7: CLARIFICATIONS is neither the single word «none» nor only lines «- YYYY-MM-DD Q: … → A: …»."""
    if "CLARIFICATIONS" not in ranges:
        return
    start, end = ranges["CLARIFICATIONS"]
    kept = [line.strip() for line in lines[start:end] if line.strip()]
    if kept != ["none"] and not (kept and all(QA_LINE.match(line) for line in kept)):
        failures.append("S7 «## CLARIFICATIONS» is neither «none» nor only «- YYYY-MM-DD Q: … → A: …» lines")


def table_cells(line):
    r"""The cells of a Markdown table row: split on its unescaped pipes, the outer pipes dropped, and «\|» read back as
    the pipe it stands for."""
    cells = CELL_SPLIT.split(line.strip())
    if cells and not cells[0].strip():
        cells = cells[1:]
    if cells and not cells[-1].strip():
        cells = cells[:-1]
    return [cell.strip().replace("\\|", "|") for cell in cells]


def coverage_rows(lines, start, end, failures):
    """The rows of the one table the COVERAGE header opens — the lines after it until the first that is no table row, its
    separator row left out. Every other table, heading and paragraph of the section is ignored, so a fixture table or a
    paragraph beside the coverage table is no failure; the header itself must be there exactly once."""
    opens = [i for i in range(start, end) if lines[i].strip() == COVERAGE_HEADER]
    if len(opens) != 1:
        failures.append(f"S8 «## COVERAGE» holds the header «{COVERAGE_HEADER}» {len(opens)} times, not once")
        return None
    rows = []
    for i in range(opens[0] + 1, end):
        if not lines[i].strip().startswith("|"):
            break
        cells = table_cells(lines[i])
        if all(set(cell) <= set("-: ") for cell in cells):
            continue
        rows.append((i + 1, cells))
    return rows


def is_test_name(name):
    """A test name in one of the plan's two forms: «Class.Method», or «<file> › <case or test name>»."""
    if TEST_NAME.match(name):
        return True
    parts = name.split("›")
    return len(parts) == 2 and bool(parts[0].strip()) and bool(parts[1].strip())


def proof_failures(ident, proof):
    """A Proof cell holds one or more backticked test names, or a complete «UNVERIFIED — <check> — <why> — <what stands
    in>» entry with its four parts non-empty; a cell that starts as that entry is read as one and as nothing else. Every
    entry of the cell is read, each one running until the next one opens or the cell ends (lane 600, 2026-11-13: a second
    entry was swallowed into the fourth part of the first, so its blank part passed). An entry that stands behind something
    else — a test name, a sentence — takes its four parts all the same (lane 600, 2026-11-13: a blank part passed behind a
    test name), and that cell still owes a test name."""
    text = proof.strip()
    # The entries are looked for outside the cell's inline code spans: a test name may hold the words of an entry, and
    # «`check.py › shows UNVERIFIED — status`» was read as an entry with a missing part and a sound row refused
    # (lane 600, 2026-11-13, Sol's hunt). The positions still index `text`, which blank_spans leaves the same length.
    spanless = blank_spans(text)
    # An entry opens on «UNVERIFIED —» followed by white space or the cell's end, not on the trailing space of
    # «UNVERIFIED — »: the cell is stripped, so an entry cut right after its dash was no entry at all and passed behind a
    # test name with none of its four parts (lane 600, 2026-11-13, Sol's hunt).
    entries = [match.start() for match in ENTRY.finditer(spanless)]
    broken = []
    for order, at in enumerate(entries):
        stop = entries[order + 1] if order + 1 < len(entries) else len(text)
        parts = text[at:stop].split(" " + DASH + " ", 3)
        if len(parts) != 4 or not all(part.strip() for part in parts):
            broken.append(f"S8 the Proof of «{ident}» is an UNVERIFIED entry without its four non-empty parts "
                          f"«UNVERIFIED — <check> — <why> — <what stands in>»: {text[at:stop][:100]}")
    if broken:
        return broken
    if entries and entries[0] == 0:
        return []
    if not any(is_test_name(name) for name in BACKTICKED.findall(text)):
        return [f"S8 the Proof of «{ident}» names no test in backticks («Class.Method» or «<file> › <case>») and is no "
                f"«UNVERIFIED — <check> — <why> — <what stands in>» entry: {text[:100]}"]
    return []


def check_coverage(lines, ranges, failures):
    """S8: the COVERAGE table against REQUIREMENTS and STORY — the header exactly once; every requirement with exactly one
    row; no row of an id REQUIREMENTS does not declare; a Criterion cell «—» or a comma-separated list of the AC ids STORY
    declares; every declared criterion carried by the row of a declared requirement; and every Proof cell in one of its two
    forms."""
    if "COVERAGE" not in ranges or "REQUIREMENTS" not in ranges:
        return
    rows = coverage_rows(lines, *ranges["COVERAGE"], failures)
    if rows is None:
        return
    declared = [ident for ident, _, _ in requirement_ids(lines, ranges["REQUIREMENTS"])]
    criteria = story_criteria(lines, ranges["STORY"]) if "STORY" in ranges else []
    seen, carried = {}, set()
    for number, cells in rows:
        if len(cells) < 3:
            failures.append(f"S8 the COVERAGE row on line {number} has no three cells: {' | '.join(cells)[:100]}")
            continue
        ident, criterion, proof = cells[0], cells[1], cells[2]
        known = bool(ID_CELL.match(ident)) and ident in declared
        if not known:
            failures.append(f"S8 the COVERAGE row on line {number} names «{ident[:40]}», which REQUIREMENTS does not declare")
        else:
            seen[ident] = seen.get(ident, 0) + 1
            if seen[ident] == 2:
                failures.append(f"S8 the requirement «{ident}» has more than one COVERAGE row")
        if criterion == DASH:
            items = []
        else:
            items = [item.strip() for item in criterion.split(",")]
            if not all(AC_CELL.match(item) and item in criteria for item in items):
                failures.append(f"S8 the Criterion cell of «{ident[:40]}» is neither «—» nor a comma-separated list of the "
                                f"AC ids STORY declares: {criterion[:80]}")
                items = []
        if known:
            carried.update(items)
        failures.extend(proof_failures(ident[:40], proof))
    for ident in declared:
        if ident not in seen:
            failures.append(f"S8 the requirement «{ident}» has no COVERAGE row")
    for criterion in criteria:
        if criterion not in carried:
            failures.append(f"S8 the criterion «{criterion}» of STORY is carried by no requirement's COVERAGE row")


def check_slices(lines, ranges, failures, version=1):
    """S9: a spec of more than six requirement numbers (a letter variant counting with its number) groups REQUIREMENTS under
    «### Slice <k> — <name>» headings, k from 1 with no gap, every requirement under exactly one slice and none before the
    first, each slice holding at least one requirement and exactly one line «Checkpoint: `<one command>`» — in version 3 one
    inline code span of any run of backticks, as its Proof Command cell is read (checkpoint_command). A spec of six or fewer
    may use slices, under the same rules."""
    if "REQUIREMENTS" not in ranges:
        return
    start, end = ranges["REQUIREMENTS"]
    numbers = {number for _, number, _ in requirement_ids(lines, (start, end))}
    heads = [(i, int(SLICE.match(lines[i]).group(1))) for i in range(start, end) if SLICE.match(lines[i])]
    for i, _ in heads:
        if not SLICE_WHOLE.match(lines[i]):
            failures.append(f"S9 the slice heading is no «### Slice <k> — <name>»: {lines[i].strip()[:100]}")
    if not heads:
        if len(numbers) > SLICE_FROM:
            failures.append(f"S9 REQUIREMENTS holds {len(numbers)} requirement numbers, more than {SLICE_FROM}, and no "
                            "«### Slice <k>» heading")
        return
    if [k for _, k in heads] != list(range(1, len(heads) + 1)):
        failures.append("S9 the slice numbers are not 1, 2, … with no gap: " + ", ".join(str(k) for _, k in heads))
    early = [lines[i] for i in range(start, heads[0][0]) if REQUIREMENT.match(lines[i])]
    if early:
        failures.append(f"S9 {len(early)} requirement(s) stand before the first slice: {early[0].strip()[:80]}")
    for position, (opens, k) in enumerate(heads):
        closes = heads[position + 1][0] if position + 1 < len(heads) else end
        body = range(opens + 1, closes)
        marks = [lines[i] for i in body if lines[i].startswith("Checkpoint:")]
        if len(marks) != 1:
            failures.append(f"S9 slice {k} holds {len(marks)} «Checkpoint:» lines, not one")
        elif not (checkpoint_command(marks[0]) if version == 3 else CHECKPOINT.match(marks[0])):
            failures.append(f"S9 the «Checkpoint:» line of slice {k} is no one command in backticks: {marks[0].strip()[:100]}")
        if not any(REQUIREMENT.match(lines[i]) for i in body):
            failures.append(f"S9 slice {k} holds no requirement")


def context_parts(lines, start, end, failures, names=CONTEXT_PARTS):
    """The subheadings of CONTEXT — the seven, or the eight of version 3: each one found exactly once mapped to its
    (start, end) line range after it. A «### » line that is none of them, a subheading missing or written twice, and the
    subheadings out of order are each a failure."""
    heads = [(i, part_name(lines[i], names), lines[i].strip()) for i in range(start, end) if lines[i].startswith(SUBHEADING)]
    word = COUNT_WORDS[len(names)]
    for _, name, text in heads:
        if name is None:
            failures.append(f"S10 {text[len(SUBHEADING):][:60]}: no subheading of CONTEXT — the {word} are "
                            + ", ".join(names))
    order = [name for _, name, _ in heads if name]
    parts = {}
    for name in names:
        count = order.count(name)
        if count != 1:
            failures.append(f"S10 {name}: the subheading «### {name}» appears {count} times, not once")
    if all(order.count(name) == 1 for name in names) and order != list(names):
        failures.append(f"S10 CONTEXT: the {word} subheadings are out of order: " + ", ".join(order))
    for k, (i, name, _) in enumerate(heads):
        if name and order.count(name) == 1:
            parts[name] = (i + 1, heads[k + 1][0] if k + 1 < len(heads) else end)
    return parts


def closes_fence(line, char, size):
    """Whether the line closes a block opened by a run of that character and length, as blank_code_and_comments reads it."""
    closer = FENCE_CLOSE.match(line)
    return bool(closer) and closer.group(1)[0] == char and len(closer.group(1)) >= size


def inside_root(path):
    """The excerpt's file as a full path when its path is relative and stays inside the repository's root, else None."""
    if os.path.isabs(path) or os.path.splitdrive(path)[0]:
        return None
    full = os.path.normpath(os.path.join(ROOT, path))
    try:
        return full if os.path.commonpath([ROOT, full]) == ROOT else None
    except ValueError:
        return None


def fences(lines, raw, start, end):
    """The fenced blocks that open between start and end: (opening line, closing line or None, the lines between them, the
    fence's indentation removed as Markdown removes it). A block opens where the blanked text left a line empty that the
    raw text holds a fence on, so a fence inside an HTML comment opens nothing, and closes as blank_code_and_comments closes
    it."""
    blocks, i = [], start
    while i < end:
        opener = FENCE_OPEN.match(raw[i]) if not lines[i] and raw[i].strip() else None
        if not opener:
            i += 1
            continue
        char, size = opener.group(1)[0], len(opener.group(1))
        indent = len(raw[i]) - len(raw[i].lstrip(" "))
        close = next((j for j in range(i + 1, len(raw)) if closes_fence(raw[j], char, size)), None)
        stop = close if close is not None else len(raw)
        body = [line[min(indent, len(line) - len(line.lstrip(" "))):] for line in raw[i + 1:stop]]
        blocks.append((i, close, body))
        i = stop + 1
    return blocks


def edge_table(lines, start, end):
    """The Edge cases table found between start and end: its header lines, and, when there is exactly one, its rows of
    EDGE_CELLS cells as (line number, cells), the separator row left out."""
    heads = [i for i in range(start, end) if lines[i].strip() == EDGE_HEADER]
    rows = []
    if len(heads) == 1:
        for i in range(heads[0] + 1, end):
            if not lines[i].strip().startswith("|"):
                break
            cells = table_cells(lines[i])
            if len(cells) == EDGE_CELLS and not all(set(cell) <= set("-: ") for cell in cells):
                rows.append((i + 1, cells))
    return heads, rows


def check_form(name, lines, raw, span, failures, template_two=False):
    """One subheading other than «Current code» against its form: at least one line of it, or for the last five exactly
    one line «none — <why>» with a why. Baseline — its «none — <why>» line and its table — is S17's to read, so any line
    passes here."""
    start, end = span
    kept = [lines[i].strip() for i in range(start, end) if lines[i].strip()]
    nones = [NONE_LINE.match(line) for line in kept if NONE_LINE.match(line)]
    may_be_none = name in MAY_BE_NONE and not (template_two and name in NEVER_NONE_IN_TEMPLATE_2)
    if nones and may_be_none:
        # The blanked text empties a fenced block, so a block beside the none line is counted from the raw text (Lane 706,
        # Sol's hunt): «none» is the subheading's only content.
        others = len(kept) - 1 + len(fences(lines, raw, start, end))
        if others:
            failures.append(f"S10 {name}: a «none — <why>» line stands beside {others} other line(s) or fenced block(s); "
                            "it must be the subheading's only line")
        elif not nones[0].group(1).strip():
            failures.append(f"S10 {name}: «none —» without its why")
        return
    if name == "Locations":
        ok = any(LOCATION.match(line) or NEW_LOCATION.match(line) for line in kept)
        want = "«- `<path>:<line>` — …», «- `<path>:<a>-<b>` — …» or «- `<path>` (new) — …»"
    elif name == "Signatures":
        # A block counts only when it holds a signature: an empty or blank block passed S10 (Lane 706, Sol's hunt).
        ok = any(any(line.strip() for line in body) for _, _, body in fences(lines, raw, start, end))
        want = "a signature in a fenced block"
    elif name == "Reuse signatures":
        ok = any(REUSE_LINE.match(line) for line in kept)
        want = "«- `<signature>` — `<path>:<line>`»"
    elif name == "Pattern":
        ok = any(PATTERN_LINE.match(line) for line in kept)
        want = "«- `<path>:<a>-<b>` — <what to copy>»"
    elif name == "Edge cases":
        heads, rows = edge_table(lines, start, end)
        ok = len(heads) == 1 and bool(rows)
        want = f"the header «{EDGE_HEADER}» once and a row of {EDGE_CELLS} cells under it"
    elif name == "Baseline":
        ok, want = True, ""
    else:
        ok = any(DO_NOT_LINE.match(line) for line in kept)
        want = "«- <the mistake> (<the lane or finding>)»"
    if not ok:
        failures.append(f"S10 {name}: holds no line of its form, {want}" + (", nor one «none — <why>» line"
                                                                           if may_be_none else ""))


def excerpts_of(lines, raw, span, failures):
    """«Current code»: every non-blank line outside an HTML comment is an anchor «`<path>:<a>-<b>`» or inside the fenced
    block right after its anchor. Returns the well-formed excerpts, (path, a, b, the anchor's line number, the block's
    lines), and reports a malformed anchor, an anchor without its block, a block without its anchor and any other text."""
    start, end = span
    blocks = {opening: (close, body) for opening, close, body in fences(lines, raw, start, end)}
    found, pending, i = [], None, start
    while i < end:
        if i in blocks:
            close, body = blocks[i]
            if close is None:
                failures.append(f"S10 Current code: the fenced block on line {i + 1} is never closed")
            elif pending == "malformed":
                pass
            elif pending:
                found.append(pending + (body,))
            else:
                failures.append(f"S10 Current code: the fenced block on line {i + 1} has no anchor «`<path>:<a>-<b>`» "
                                "on the line before it")
            pending = None
            i = (close if close is not None else end) + 1
            continue
        text = lines[i].strip()
        if text:
            anchor = ANCHOR.match(text)
            if pending and pending != "malformed":
                failures.append(f"S10 Current code: the anchor «`{pending[0]}:{pending[1]}-{pending[2]}`» on line "
                                f"{pending[3]} has no fenced block after it")
            if anchor:
                pending = (anchor.group(1), int(anchor.group(2)), int(anchor.group(3)), i + 1)
            elif text.startswith("`"):
                failures.append(f"S10 Current code: a malformed anchor on line {i + 1}, not «`<path>:<a>-<b>`»: {text[:80]}")
                pending = "malformed"
            else:
                failures.append(f"S10 Current code: stray text on line {i + 1}, neither an anchor nor its fenced block: "
                                f"{text[:80]}")
                pending = None
        i += 1
    if pending and pending != "malformed":
        failures.append(f"S10 Current code: the anchor «`{pending[0]}:{pending[1]}-{pending[2]}`» on line {pending[3]} "
                        "has no fenced block after it")
    return found


def locations_of(lines, span):
    """Every Locations line that is not new, as (path, a, b): «<path>:<a>» is the range a to a."""
    found = []
    for i in range(*span):
        match = LOCATION.match(lines[i].strip())
        if match:
            found.append((match.group(1), int(match.group(2)), int(match.group(3) or match.group(2))))
    return found


def check_context(lines, raw, ranges, failures, version=1):
    """S10: the CONTEXT section's shape. Returns the excerpts S11 compares; none when CONTEXT is missing (S1) or empty
    (S2), which those codes already report."""
    if "CONTEXT" not in ranges or is_empty(lines, "CONTEXT", *ranges["CONTEXT"], version):
        return []
    names = context_names(version)
    parts = context_parts(lines, *ranges["CONTEXT"], failures, names)
    for name in names:
        if name in parts and name != "Current code":
            check_form(name, lines, raw, parts[name], failures, version >= 2)
    if "Current code" not in parts:
        return []
    found = excerpts_of(lines, raw, parts["Current code"], failures)
    if "Locations" in parts:
        held = {(path, a, b) for path, a, b, _, _ in found}
        for path, a, b in locations_of(lines, parts["Locations"]):
            if (path, a, b) not in held:
                failures.append(f"S10 Current code: missing excerpt for {path}:{a}-{b}")
    return found


def check_excerpts(found, failures):
    """S11: each excerpt equals lines a to b of its file, read from the repository's root as UTF-8 with or without a
    byte-order mark, compared line by line without each line's trailing spaces, tabs and carriage return. The file's text
    is never printed, only the number of the first line that differs."""
    for path, a, b, _, body in found:
        where = f"`{path}:{a}-{b}`"
        full = inside_root(path)
        if full is None:
            failures.append(f"S11 {where} is not a path inside the repository")
            continue
        try:
            text = io.open(full, "rb").read().decode("utf-8-sig")
        except FileNotFoundError:
            failures.append(f"S11 {where} names a file that does not exist")
            continue
        except (OSError, UnicodeDecodeError) as problem:
            failures.append(f"S11 {where} cannot be read as UTF-8: {type(problem).__name__}")
            continue
        file_lines = text.split("\n")
        if file_lines and file_lines[-1] == "":
            file_lines.pop()
        if a < 1 or b < a or b > len(file_lines):
            failures.append(f"S11 {where} is a range outside the file, which has {len(file_lines)} line(s)")
            continue
        want = [line.rstrip(TRAILING) for line in file_lines[a - 1:b]]
        got = [line.rstrip(TRAILING) for line in body]
        differs = next((k for k in range(max(len(want), len(got)))
                        if k >= len(want) or k >= len(got) or want[k] != got[k]), None)
        if differs is not None:
            failures.append(f"S11 {where} differs from the file at its line {a + differs}: the excerpt holds {len(got)} "
                            f"line(s), the range {len(want)}")


def template_version(raw):
    """The version number of the first line «<!-- spec-template: <n> -->» on a line of its own before the first «## » line,
    or 1 when there is none; raw is the file's lines as read, before the comments are blanked. The digits are read through
    decimal, so a number past int()'s limit for digits is still a number (KNOWN_VERSIONS)."""
    for line in raw:
        if line.startswith("## "):
            return 1
        found = SPEC_MARKER.match(line.strip())
        if found:
            return int(decimal.Decimal(found.group(1)))
    return 1


def context_names(version):
    """The subheadings CONTEXT holds in that version of the template."""
    return CONTEXT_PARTS_3 if version == 3 else CONTEXT_PARTS


def unfilled(cell):
    """A cell with nothing in it but dashes and spaces."""
    return not cell.strip(" " + DASH + "-")


def proof_names(proof):
    """The test names a Proof cell names, as S8 reads them: the backticked ones in a test-name form, those before the
    first UNVERIFIED entry — a cell that opens with an entry names none."""
    text = proof.strip()
    entries = [match.start() for match in ENTRY.finditer(blank_spans(text))]
    if entries:
        text = text[:entries[0]]
    return [name for name in BACKTICKED.findall(text) if is_test_name(name)]


def tests_table_rows(lines, start, end, failures):
    """The rows of the one table the TESTS_HEADER opens inside COVERAGE, as (line number, cells), or None after a failure
    when the header is not there exactly once."""
    opens = [i for i in range(start, end) if lines[i].strip() == TESTS_HEADER]
    if len(opens) != 1:
        failures.append(f"S12 «## COVERAGE» holds the header «{TESTS_HEADER}» {len(opens)} times, not once")
        return None
    rows = []
    for i in range(opens[0] + 1, end):
        if not lines[i].strip().startswith("|"):
            break
        cells = table_cells(lines[i])
        if not all(set(cell) <= set("-: ") for cell in cells):
            rows.append((i + 1, cells))
    return rows


def sole_table(lines, raw, start, end, header):
    """Version 3's one table of a subsection (Proof, Gate checks, Baseline): (how many tables — runs of lines starting
    «|» — stand between start and end, how many other lines and fenced blocks stand there, its rows). The rows are the
    lines after its header and its separator row, a row of blank cells kept as a row, as (line number, cells); they are
    None unless exactly one table stands there and nothing else, its first line is the header, its second a separator row
    of as many cells as the header, and no later row is a separator row. A table row starts «|» after at most three
    spaces (TABLE_ROW), as Markdown has it: four spaces make a code block, which counts as another line."""
    blocks, opened, others = [], None, len(fences(lines, raw, start, end))
    for i in range(start, end + 1):
        row = i < end and TABLE_ROW.match(lines[i]) is not None
        if row and opened is None:
            opened = i
        elif not row and opened is not None:
            blocks.append((opened, i))
            opened = None
        if i < end and not row and lines[i].strip():
            others += 1
    if len(blocks) != 1 or others:
        return len(blocks), others, None
    first, stop = blocks[0]
    cells = table_cells(lines[first + 1]) if first + 1 < stop else []
    separator = len(cells) == len(table_cells(header)) and all(SEPARATOR_CELL.match(cell) for cell in cells)
    if lines[first].strip() != header or not separator:
        return 1, 0, None
    rows = [(i + 1, table_cells(lines[i])) for i in range(first + 2, stop)]
    if any(cells and all(SEPARATOR_CELL.match(cell) for cell in cells) for _, cells in rows):
        return 1, 0, None            # a second separator row is a second header inside the table (the hunt of round 4)
    return 1, 0, rows


def span_content(cell):
    """The content of a cell that is exactly one inline code span — a run of backticks, a content holding no run of that
    length, the same run — with one space dropped from each side when both sides hold one, as Markdown reads it; None for
    any other cell, and for a span holding spaces alone, which names no command, log or line (lane 980, 2026-12-01, the
    hunt of round 3: «` `» stood as a Proof command)."""
    found = SOLE_SPAN.match(cell)
    if not found or re.search(r"(?<!`)" + found.group(1) + r"(?!`)", found.group(2)) or not found.group(2).strip():
        return None
    content = found.group(2)
    if content[0] == " " and content[-1] == " ":
        content = content[1:-1]
    return content


def checkpoint_command(line):
    """Version 3: the command of a «Checkpoint:» line whose rest is exactly one inline code span (span_content), or None."""
    found = CHECKPOINT_COMMAND.match(line)
    return span_content(found.group(1)) if found else None


def check_tests_table(lines, ranges, failures):
    """S12 (template 2): one row of the Tests table for each test the Proof cells of the R table name, and every row whole.
    A COVERAGE that is empty, whose R table S8 already refuses, or that names no test, adds nothing."""
    if "COVERAGE" not in ranges or is_empty(lines, "COVERAGE", *ranges["COVERAGE"]):
        return
    start, end = ranges["COVERAGE"]
    named = []
    for _, cells in coverage_rows(lines, start, end, []) or []:
        for name in proof_names(cells[2]) if len(cells) >= 3 else []:
            if name not in named:
                named.append(name)
    if not named:
        return
    rows = tests_table_rows(lines, start, end, failures)
    if rows is None:
        return
    held = {}
    for number, cells in rows:
        if len(cells) != TESTS_CELLS:
            failures.append(f"S12 the Tests row on line {number} has {len(cells)} cells, not {TESTS_CELLS}: "
                            f"{' | '.join(cells)[:100]}")
            continue
        sole = TEST_CELL.match(cells[0])
        if not sole:
            failures.append(f"S12 the Test cell on line {number} is not one backticked test name: {cells[0][:80]}")
        else:
            name = sole.group(1)
            held[name] = held.get(name, 0) + 1
            if held[name] == 2:
                failures.append(f"S12 the test «{name[:60]}» has more than one row in the Tests table")
            elif name not in named:
                failures.append(f"S12 the Tests row on line {number} is for «{name[:60]}», which no Proof cell names")
        for label, cell in zip(("Arrange", "Act", "Assert"), cells[1:]):
            if unfilled(cell):
                failures.append(f"S12 the {label} cell of the Tests row on line {number} is empty")
        if not BACKTICKED.search(cells[3]):
            failures.append(f"S12 the Assert cell of the Tests row on line {number} holds no inline code, the exact value "
                            "or expression asserted")
    for name in named:
        if name not in held:
            failures.append(f"S12 the test «{name[:60]}» that a Proof cell names has no row in the Tests table")


def check_edge_tags(lines, ranges, failures, version=2):
    """S13 (templates 2 and 3): each of the version's EDGE_TAGS_BY_VERSION begins the Case cell of a row of the Edge cases table that answers it — an
    Expected cell that is not empty, or «n/a — <why>» with a Test cell «—» — and no Expected cell starts with «n/a» without
    its reason. An Edge cases with no table is S10's to refuse."""
    if "CONTEXT" not in ranges or is_empty(lines, "CONTEXT", *ranges["CONTEXT"], version):
        return
    tags = EDGE_TAGS_BY_VERSION[version]
    span = context_parts(lines, *ranges["CONTEXT"], [], context_names(version)).get("Edge cases")
    rows = edge_table(lines, *span)[1] if span else []
    answered = set()
    for number, cells in rows:
        case, expected, test = cells[0], cells[2], cells[3]
        not_applicable = expected.startswith(NOT_APPLICABLE)
        if not_applicable and not NA_ANSWER.match(expected):
            failures.append(f"S13 the Expected cell on line {number} starts with «{NOT_APPLICABLE}» and gives no reason "
                            f"after «{NOT_APPLICABLE} {DASH} »: {expected[:80]}")
        if unfilled(expected) or (not_applicable and not (NA_ANSWER.match(expected) and test == DASH)):
            continue
        answered.update(tag for tag in tags if case.startswith(tag))
    for tag in tags if rows else ():
        if tag not in answered:
            failures.append(f"S13 the edge-case tag {tag} begins no row's Case cell that answers it — an Expected cell, or "
                            f"«{NOT_APPLICABLE} {DASH} <why>» with the Test cell «{DASH}»")


def done_parts(lines, start, end):
    """DONE WHEN's subsections of DONE_PARTS, each heading the name alone, as {name: [(heading line, first line after it,
    line it ends at)]}: a subsection runs to the next «### » line or the section's end."""
    heads = [(i, part_name(lines[i], DONE_PARTS)) for i in range(start, end) if lines[i].startswith(SUBHEADING)]
    spans = {name: [] for name in DONE_PARTS}
    for k, (i, name) in enumerate(heads):
        if name:
            spans[name].append((i, i + 1, heads[k + 1][0] if k + 1 < len(heads) else end))
    return spans


def blank_row(cells):
    """A table row whose every cell is blank: one defect of its own, never read as a separator row."""
    return all(not cell.strip() for cell in cells)


def none_answer(lines, raw, start, end):
    """A subsection's «none — <why>» answer: None when it holds no «none —» line, else the defect it has — «» when it is
    the subsection's only line, with no fenced block beside it, written with one space on each side of «—», and gives its
    why."""
    kept = [lines[i].strip() for i in range(start, end) if lines[i].strip()]
    nones = [NONE_LINE.match(line) for line in kept if NONE_LINE.match(line)]
    if not nones:
        return None
    # The blanked text empties a fenced block, so a block beside the none line is counted from the raw text, as S10 does.
    if len(kept) != 1 or fences(lines, raw, start, end):
        return "a «none — <why>» line stands beside other lines or a fenced block; it must be the only one"
    if not nones[0].group(1).strip():
        return "«none —» without its why"
    return "" if NONE_ANSWER.match(kept[0]) else f"«{kept[0][:60]}» is no «none — <why>», one space on each side of «—»"


def proof_table(lines, raw, spans, failures):
    """S15 (version 3): the one «### Proof» subsection and its one table. Returns (the P ids, the commands) when the Proof
    index is usable — exactly one subsection holding exactly one table, which opens with the right header, and P1, P2, …
    with no gap or repeat — else None after one structural failure; a cell that breaks its form is a failure of its own and
    leaves the index usable, while a blank row is one failure that leaves it unusable."""
    proofs = spans["Proof"]
    if len(proofs) != 1:
        failures.append(f"S15 DONE WHEN holds «### Proof» {len(proofs)} times, not once")
        return None
    _, first, stop = proofs[0]
    tables, others, rows = sole_table(lines, raw, first, stop, PROOF_HEADER)
    if rows is None:
        failures.append(f"S15 «### Proof» holds {tables} table(s) and {others} other line(s) or fenced block(s), not one "
                        f"table alone that opens with the header «{PROOF_HEADER}» and its separator row of "
                        f"{PROOF_CELLS} cells")
        return None
    if not rows:
        failures.append("S15 the Proof table holds no row")
        return None
    usable, ids, commands, logs = True, [], [], []
    for number, cells in rows:
        if blank_row(cells):
            failures.append(f"S15 the Proof row on line {number} is blank")
            usable = False
            continue
        if len(cells) != PROOF_CELLS:
            failures.append(f"S15 the Proof row on line {number} has {len(cells)} cells, not {PROOF_CELLS}: "
                            f"{' | '.join(cells)[:100]}")
            usable = False
            continue
        proof, command, log, expected = cells
        if PROOF_ID.match(proof):
            ids.append(proof)
        else:
            failures.append(f"S15 the Proof cell on line {number} is no «P<k>»: {proof[:40]}")
            usable = False
        content = span_content(command)
        if content is not None:
            commands.append(content)
        else:
            failures.append(f"S15 the Command cell of {proof[:20]} (line {number}) is not exactly one inline code span "
                            f"holding more than spaces: {command[:80]}")
        log_name = span_content(log)
        if not log_name or not log_name.endswith(LOG_SUFFIX):
            failures.append(f"S15 the Log cell of {proof[:20]} (line {number}) is not one inline code span ending "
                            f"«{LOG_SUFFIX}»: {log[:80]}")
        elif log_name in logs:
            failures.append(f"S15 the log «{log_name[:80]}» stands in the Proof table twice (line {number})")
        else:
            logs.append(log_name)
        if unfilled(expected):
            failures.append(f"S15 the Expected line cell of {proof[:20]} (line {number}) is blank")
    if usable and ids != [f"P{k}" for k in range(1, len(ids) + 1)]:
        failures.append("S15 the Proof ids are not P1, P2, … with no gap or repeat: " + ", ".join(ids))
        usable = False
    return (ids, commands) if usable else None


def check_conditions(lines, start, end, spans, ids, failures):
    """S15: DONE WHEN's numbered conditions — the lines starting «<digits>. » outside the two subsections — stand at least
    once before its first «### » line, and each such line itself names a P id of the table and none absent from it: a P id
    on a line that continues it does not count."""
    covered = set()
    for name in DONE_PARTS:
        for head, _, stop in spans[name]:
            covered.update(range(head, stop))
    first_subsection = next((i for i in range(start, end) if lines[i].startswith(SUBHEADING)), end)
    conditions = [i for i in range(start, end) if i not in covered and NUMBERED.match(lines[i])]
    if not any(i < first_subsection for i in conditions):
        failures.append("S15 DONE WHEN: no numbered condition before the subsections")
    for i in conditions:
        text = lines[i]
        mentioned = list(dict.fromkeys(PROOF_MENTION.findall(text)))
        if not any(ident in ids for ident in mentioned):
            failures.append(f"S15 the condition on line {i + 1} names no P id of the Proof table: {text.strip()[:80]}")
        for ident in mentioned:
            if ident not in ids:
                failures.append(f"S15 the condition on line {i + 1} names {ident}, which the Proof table does not hold")


def check_checkpoints(lines, ranges, commands, failures):
    """S15: every slice's Checkpoint line (S9's own form, from the first «### Slice» heading on) is the Command cell of a
    Proof row, character for character; a «Checkpoint:» line before the first slice is no slice's and is not read."""
    if "REQUIREMENTS" not in ranges:
        return
    start, end = ranges["REQUIREMENTS"]
    first_slice = next((i for i in range(start, end) if SLICE.match(lines[i])), end)
    for i in range(first_slice, end):
        command = checkpoint_command(lines[i])
        if command and command not in commands:
            failures.append(f"S15 the Checkpoint on line {i + 1} is the Command cell of no Proof row, character for "
                            f"character: {command[:100]}")


def check_gate_checks(lines, raw, spans, failures):
    """S16 (version 3): the one «### Gate checks» subsection, after «### Proof» when both stand once, holding either one
    «none — <why>» line and nothing else, or one table and nothing else, which opens with its header and holds at least one
    row whose cells are not blank."""
    gates = spans["Gate checks"]
    if len(gates) != 1:
        failures.append(f"S16 DONE WHEN holds «### Gate checks» {len(gates)} times, not once")
        return
    head, first, stop = gates[0]
    if len(spans["Proof"]) == 1 and head < spans["Proof"][0][0]:
        failures.append("S16 «### Gate checks» stands before «### Proof»; it comes after it")
    defect = none_answer(lines, raw, first, stop)
    if defect is not None:
        if defect:
            failures.append(f"S16 «### Gate checks»: {defect}")
        return
    tables, others, rows = sole_table(lines, raw, first, stop, GATE_HEADER)
    if not rows:
        failures.append(f"S16 «### Gate checks» holds no «none — <why>» line, and {tables} table(s) and {others} other "
                        f"line(s) or fenced block(s), not one table alone that opens with the header «{GATE_HEADER}», its "
                        f"separator row of {GATE_CELLS} cells and a row")
        return
    for number, cells in rows:
        if len(cells) != GATE_CELLS or any(unfilled(cell) for cell in cells):
            failures.append(f"S16 the Gate checks row on line {number} has no {GATE_CELLS} filled cells: "
                            f"{' | '.join(cells)[:100]}")


def check_done_when(lines, raw, ranges, failures):
    """S15 and S16 (version 3): DONE WHEN's Proof and Gate checks subsections. Returns the Proof ids when the Proof index
    is usable, else None; a DONE WHEN that is missing or empty is S1's and S2's, and is read by neither."""
    if "DONE WHEN" not in ranges or is_empty(lines, "DONE WHEN", *ranges["DONE WHEN"], 3):
        return None
    start, end = ranges["DONE WHEN"]
    spans = done_parts(lines, start, end)
    index = proof_table(lines, raw, spans, failures)
    if index:
        check_conditions(lines, start, end, spans, index[0], failures)
        check_checkpoints(lines, ranges, index[1], failures)
    check_gate_checks(lines, raw, spans, failures)
    return index[0] if index else None


def check_baseline(lines, raw, ranges, ids, failures):
    """S17 (version 3): CONTEXT's Baseline holds either one line «none — <why>» and nothing else, or one table that opens
    with its header — and nothing else — whose rows are the P ids of the Proof table, each once, none other, with At
    baseline and Source filled. With no usable index (ids None) the table's own shape, cells and repeated ids are read, and
    its ids are not matched with the Proof table's."""
    if "CONTEXT" not in ranges or is_empty(lines, "CONTEXT", *ranges["CONTEXT"], 3):
        return
    span = context_parts(lines, *ranges["CONTEXT"], [], CONTEXT_PARTS_3).get("Baseline")
    if span is None:
        return
    defect = none_answer(lines, raw, *span)
    if defect is not None:
        if defect:
            failures.append(f"S17 «### Baseline»: {defect}")
        return
    tables, others, rows = sole_table(lines, raw, *span, BASELINE_HEADER)
    if rows is None:
        failures.append(f"S17 «### Baseline» holds no «none — <why>» line, and {tables} table(s) and {others} other "
                        f"line(s) or fenced block(s), not one table alone that opens with the header «{BASELINE_HEADER}» "
                        f"and its separator row of {BASELINE_CELLS} cells")
        return
    named = []
    for number, cells in rows:
        if blank_row(cells):
            failures.append(f"S17 the Baseline row on line {number} is blank")
            continue
        if len(cells) != BASELINE_CELLS:
            failures.append(f"S17 the Baseline row on line {number} has {len(cells)} cells, not {BASELINE_CELLS}: "
                            f"{' | '.join(cells)[:100]}")
            continue
        proof, at_baseline, source = cells
        if PROOF_ID.match(proof):
            named.append(proof)
        else:
            failures.append(f"S17 the Proof cell on line {number} is no «P<k>»: {proof[:40]}")
        for label, cell in (("At baseline", at_baseline), ("Source", source)):
            if unfilled(cell):
                failures.append(f"S17 the {label} cell of the Baseline row on line {number} is blank")
    for ident in dict.fromkeys(named):
        if named.count(ident) > 1:
            failures.append(f"S17 the Baseline names {ident} {named.count(ident)} times")
    if ids is None:
        return
    for ident in dict.fromkeys(named):
        if ident not in ids:
            failures.append(f"S17 the Baseline names {ident}, which the Proof table does not hold")
    for ident in ids:
        if ident not in named:
            failures.append(f"S17 the Baseline has no row for {ident}")


def check_files(lines, raw, ranges, failures):
    """S18 (version 3): every line of FILES is a bullet «- `<path>` (new) — [<tag>] — <why>» of a tag of FILES_TAGS, but for
    one closing line FILES_CLOSING, its last, without the word «except»; a fenced block is no bullet. Every path a Locations
    line names, with or without its reason, is the path of a bullet — a bullet whose tag or reason is broken still registers
    its path, so one defect is one failure."""
    if "FILES" not in ranges or is_empty(lines, "FILES", *ranges["FILES"]):
        return
    start, end = ranges["FILES"]
    registered, closings, last = set(), [], None
    for i in range(start, end):
        text = lines[i].rstrip()
        if not text.strip():
            continue
        last = i
        path = FILES_PATH.match(text)
        if path:
            registered.add(path.group(1))
        if FILES_BULLET.match(text):
            continue
        if text.startswith(FILES_CLOSING):
            closings.append(i)
            if EXCEPT_WORD.search(text):
                failures.append(f"S18 FILES line {i + 1} is the closing line and holds the word «except»: {text[:100]}")
        else:
            failures.append(f"S18 FILES line {i + 1} is no bullet «- `<path>` (new) — [<tag>] — <why>» with a tag of "
                            f"{', '.join(FILES_TAGS)}: {text.strip()[:100]}")
    for opening, _, _ in fences(lines, raw, start, end):
        failures.append(f"S18 FILES line {opening + 1} opens a fenced block, which is no bullet")
    if not closings:
        failures.append(f"S18 FILES has no closing line «{FILES_CLOSING}»")
    for i in closings[1:]:
        failures.append(f"S18 FILES line {i + 1} is a second closing line «{FILES_CLOSING}»; one stands, the last")
    if len(closings) == 1 and closings[0] != last:
        failures.append(f"S18 FILES line {closings[0] + 1}, the closing line, is followed by other lines; it stands last")
    if "CONTEXT" not in ranges or is_empty(lines, "CONTEXT", *ranges["CONTEXT"], 3):
        return
    span = context_parts(lines, *ranges["CONTEXT"], [], CONTEXT_PARTS_3).get("Locations")
    named = []
    for i in range(*span) if span else ():
        found = LOCATED_PATH.match(lines[i].strip())
        if found and found.group(1) not in registered and found.group(1) not in named:
            named.append(found.group(1))
            failures.append(f"S18 the Locations path «{found.group(1)}» is the path of no FILES bullet")


def check_assert_cells(lines, ranges, failures):
    """S19 (version 3): an Assert cell of the Tests table holds, outside its inline code, none of ASSERT_WORDS."""
    if "COVERAGE" not in ranges or is_empty(lines, "COVERAGE", *ranges["COVERAGE"]):
        return
    for _, cells in tests_table_rows(lines, *ranges["COVERAGE"], []) or ():
        if len(cells) != TESTS_CELLS:
            continue
        sole = TEST_CELL.match(cells[0])
        plain = blank_inline_code(cells[3])
        for word, pattern in ASSERT_PATTERNS:
            if pattern.search(plain):
                failures.append(f"S19 the Assert cell of «{(sole.group(1) if sole else cells[0])[:60]}» holds «{word}» "
                                "outside its inline code")


def labels_in(pattern, line, plain):
    """Every match of a ruling's label that stands outside the inline code (found in plain, the line with its spans
    blanked) and is written whole in the line itself — its space included, so «weighed:`x`» is no label, whose space
    was the blanked span's."""
    return [found for found in pattern.finditer(plain) if line[found.start():found.end()] == found.group(0)]


def cited_check(line, at, spans):
    """Whether the text at that column is «none — <why>», or one whole inline code span (inline_code: spans maps each
    span's start to its end) holding «<path>:<line>» whose path holds a «/» or a «.»."""
    if CHECKED_NONE.match(line, at):
        return True
    content = span_content(line[at:spans[at]]) if at in spans else None
    cited = CITATION.match(content) if content else None
    return bool(cited) and ("/" in cited.group(1) or "." in cited.group(1))


def sound_ruling(line):
    """Whether a ruling's text holds, outside its inline code, a label «weighed: » followed by text — words or inline
    code, anything but white space and dashes (WEIGHED_TEXT) — before a label «checked: » followed by a citation
    (cited_check). Each «checked: » is paired with the nearest «weighed: » before it, so a «checked:» in the ruling's prose
    before its «weighed:» hides no field after it (lane 980, 2026-12-01, the verify of round 3), an empty «weighed:» never
    borrows a later label as its text (the verify of round 4: «weighed: — weighed: — checked: none» passed), and a tab is
    no text."""
    spans = inline_code(line)
    plain = blank_inline_code(line)
    weighed_labels = labels_in(WEIGHED_LABEL, line, plain)
    for checked in labels_in(CHECKED_LABEL, line, plain):
        before = [weighed for weighed in weighed_labels if weighed.end() <= checked.start()]
        if before and WEIGHED_TEXT.search(line, before[-1].end(), checked.start()) and cited_check(line, checked.end(), spans):
            return True
    return False


def check_amendments(lines, failures):
    """S20 (version 3): every line starting «- » under a «## AMENDMENTS» heading is a ruling «- A<k> … weighed: <text> …
    checked: `<path>:<line>`», or «checked: none — <why>» (sound_ruling); a line that is not is named by its A id when it
    has one (RULING), else by its line number; an A id written twice is one failure. The section ends at the next «# » or
    «## » heading."""
    seen, inside = {}, False
    for i, line in enumerate(lines):
        if line.startswith("# ") or line.startswith("## "):
            inside = line.startswith(AMENDMENTS)       # a level-one heading ends the section too (the hunt of round 4)
        if not inside or not line.startswith("- "):
            continue
        ruling = RULING.match(line)
        ident = f"A{ruling.group(1)}" if ruling else f"on line {i + 1}"
        if not (ruling and line[ruling.end():].startswith(" ") and sound_ruling(line)):
            failures.append(f"S20 the ruling {ident} is not «- A<k> … weighed: <text> … checked: `<path>:<line>` or none — "
                            f"<why>»: {line[:100]}")
        if ruling:
            seen[ident] = seen.get(ident, 0) + 1
            if seen[ident] == 2:
                failures.append(f"S20 the ruling id {ident} is used twice")


def read(path):
    """The file as one text, LF line ends, a byte-order mark dropped; None when it cannot be read."""
    try:
        raw = io.open(path, "rb").read()
    except OSError as problem:
        print(f"cannot read {path}: {problem}", file=sys.stderr)
        return None
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError as problem:
        print(f"cannot read {path} as UTF-8: {problem}", file=sys.stderr)
        return None
    return text.replace("\r\n", "\n").replace("\r", "\n")


def failures_of(text):
    """Every failure of the text, in the codes' order — the one place the checks are run."""
    raw = text.split("\n")
    version = template_version(raw)
    if version not in KNOWN_VERSIONS:
        return [f"S14 the marker names version {decimal.Decimal(version)}; the checker knows 2 and 3"]
    body = blank_code_and_comments(text, version)
    lines = body.split("\n")
    spanless_lines = blank_spans(body).split("\n")
    loose_lines = blank_quotes(blank_spans(body)).split("\n")
    order, ranges = sections_of(lines)
    failures = []
    check_headings(order, failures)
    empty = check_empty(lines, ranges, failures, version)
    # Version 3: an empty STORY, CLARIFICATIONS or COVERAGE is S2's alone, so the unfilled template fails S2 and nothing
    # else (A19); a version 1 or 2 spec keeps its output.
    quiet = empty if version == 3 else set()
    check_marker(spanless_lines, failures)
    check_requirements(lines, ranges, failures)
    check_vague(lines, loose_lines, ranges, failures)
    if "STORY" not in quiet:
        check_story(lines, ranges, failures)
    if "CLARIFICATIONS" not in quiet:
        check_clarifications(lines, ranges, failures)
    if "COVERAGE" not in quiet:
        check_coverage(lines, ranges, failures)
    check_slices(lines, ranges, failures, version)
    check_excerpts(check_context(lines, raw, ranges, failures, version), failures)
    if version >= 2:
        check_tests_table(lines, ranges, failures)
        check_edge_tags(lines, ranges, failures, version)
    if version == 3:
        check_baseline(lines, raw, ranges, check_done_when(lines, raw, ranges, failures), failures)
        check_files(lines, raw, ranges, failures)
        check_assert_cells(lines, ranges, failures)
        check_amendments(lines, failures)
    return failures


def check_file(path, root):
    """The failures of the spec at path, its excerpts read from root (the task's worktree); None when either cannot be read."""
    global ROOT
    if not os.path.isdir(root):
        print("no such root: " + root, file=sys.stderr)
        return None
    ROOT = os.path.abspath(root)
    text = read(path)
    return None if text is None else failures_of(text)


USAGE = "usage: python -I lane_spec.py [--root <dir>] <SPEC.md>"


def main(argv):
    """With --root the excerpts are read from that checkout (the gate a lane is cut from), else from the script's own."""
    global ROOT
    args = argv[1:]
    if len(args) == 3 and args[0] == "--root":
        if not os.path.isdir(args[1]):
            print("no such root: " + args[1], file=sys.stderr)
            return 2
        ROOT = os.path.abspath(args[1])
        args = args[2:]
    if len(args) != 1 or args[0] == "--root":
        print(USAGE, file=sys.stderr)
        return 2
    text = read(args[0])
    if text is None:
        return 2
    failures = failures_of(text)
    for failure in failures:
        print("FAIL " + failure)
    print(f"spec-check: {len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
