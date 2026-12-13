# Lane <n> — <what the lane does> (rows <ids>)
<!-- spec-template: 3 -->

## STORY
<!-- What the row's story in the work tracker says, as the scout quoted it at the top of SCOUT.md, and the date it was read (CLAUDE.md «Before a row is worked»):
     the date written YYYY-MM-DD, and the story's criteria one per line, «AC<k>. <text>». A row with no story
     lists its own points the same way. The date and the AC lines belong inside this section, never in a
     preamble above it. -->

## CLARIFICATIONS
<!-- «none», or one line per answer: «- YYYY-MM-DD Q: <question as asked> → A: <answer as given>». While a point
     is still open it stands in the draft as the marker `[NEEDS CLARIFICATION: <the point>]` in the text where it
     belongs, and its answer replaces that marker with its dated line here; a marker left in plain text anywhere
     in the file refuses the spec (`.factory/tools/factory/lane_spec.py`, code S3). -->

## GOAL
<!-- One sentence: what is true when the lane is done. -->

## FILES
<!-- Every file the lane may touch, one bullet per file: «- `<path>` (new) — [<tag>] — <why>», « (new)» only for a file the lane
     adds, the tag one of `code`, `test`, `guard`, `registration`, `fake`, `fixture`, `doc`, `prompt`; then one closing line,
     the last and written once, «Every other file is hands-off.» holding no word «except»; no fenced block. Built from the editable paths of Locations and the scout's
     Touch list, each path once: a scout tag that is also a FILES tag is kept; `caller` becomes `code` for a production caller
     and `test` for a test caller (the role kept in the reason); a path with no Touch list entry gets the FILES tag that
     applies; a path with several roles gets one tag and names the others in its reason; a read-only dependency of the Touch
     list does not go in FILES. Every path a Locations line names is a bullet here (`.factory/tools/factory/lane_spec.py`, S18). -->

## CONTEXT
<!-- The facts the coder starts from, so it searches nothing again: written from the scout's `SCOUT.md`
     (`.claude/skills/scout/PROMPT_SCOUT.md`), gathered from the code before this spec. Eight subheadings, each once and in
     this order, `### Baseline` last; each of Signatures, Reuse signatures, Pattern, Do not and Baseline may instead hold
     exactly one line «none — <why>», and Edge cases may not.
     `.factory/tools/factory/lane_spec.py` checks the shape (S10) and proves every excerpt of «Current code» equal to its file on
     disk (S11). -->

### Locations
<!-- One line per change, its path relative to the repository's root: «- `<path>:<line>` — <what changes>» or
     «- `<path>:<a>-<b>` — <what changes>»; a new file «- `<path>` (new) — <what it holds>». -->

### Current code
<!-- For each location that is not new: a line holding only «`<path>:<a>-<b>`» — the path and range of its Locations
     line, a «<path>:<a>» written «<path>:<a>-<a>» — and right after it a fenced block of exactly those lines, copied
     verbatim from the file (trailing spaces aside). A block whose lines hold a run of three backticks is fenced with a
     longer run. Nothing else stands here. -->

### Signatures
<!-- Each new or changed function, type, component or hook: its exact signature, in a fenced block. -->

### Reuse signatures
<!-- One line per reused item: «- `<signature>` — `<path>:<line>`» (code-rules.md «Reuse is proved»). -->

### Pattern
<!-- One line: «- `<path>:<a>-<b>` — <what to copy from it>», the closest existing piece of the same kind. -->

### Edge cases
<!-- One table, its header «| Case | Input | Expected | Test |», one row of four cells per case. It holds at least one row
     for each of the eleven tags: the six `[empty]`, `[blank]`, `[unset]`, `[too large]`, `[second caller]`, `[exists]`,
     and these five, one line of meaning each:
     `[concurrent]` — two callers at once and the order they finish in.
     `[cancelled]` — the token fires mid-way.
     `[fails midway]` — a rollback, a partial write, one item of many failing.
     `[resumed]` — a restart, a second run, a re-entry after a recorded step.
     `[stale]` — an outdated answer, an older version, a cache across a change.
     The row's Case cell starts with its tag; a tag that does not apply has the Expected cell «n/a — <why>» and the Test
     cell «—»; rows without a tag may follow. «none — <why>» is not allowed here (`.factory/tools/factory/lane_spec.py`, codes S10,
     S13). -->

### Do not
<!-- One line per mistake to avoid, «- <the mistake> (<the earlier lane or finding it comes from>)». -->

### Baseline
<!-- «none — <why>» as its only line, or one table and no other, its header «| Proof | At baseline | Source |», one row for
     each P id of DONE WHEN's Proof table and no other (code S17): written from the scout's Baseline — each Proof command is matched to the scout's Command
     cell character for character and its P id written in the Proof cell, the count or the failures already there and their
     Source carried over; a Proof command no scout row matches gets «not run — no matching scout command» with the Source
     «SCOUT.md — Baseline». -->

## REQUIREMENTS
<!-- «R<k>. » at the start of a line, R1, R2, … Rn with each number once (a letter variant such as R4a counts
     with its number); numbers, not adjectives — «visible», «fast», «clearly», «any width» are defects; an
     infinite state space names its sample points; a ratio or a budget states its denominator. More than six
     requirements are grouped under «### Slice <k> — <name>» headings, k from 1 with no gap, every requirement
     under exactly one slice, each slice holding exactly one line «Checkpoint: `<one command>`», the command of a Proof row's
     Command cell written as it runs: its pipes bare, never `\|`, which only the table cell needs (a backtick in it fenced by a
     run of two). A sentence about what the code does today cites its «Current code» excerpt, `<path>:<a>-<b>`. -->

## COVERAGE
<!-- One table, its header «| R | Criterion | Proof |», one row per requirement: the R id; the AC ids of STORY it
     carries, comma-separated, or «—» for a requirement no criterion asks for; and the proof — one or more test
     names in backticks («Class.Method», or «<file> › <case>»), or a line in the form of CLAUDE.md «When rules
     conflict…», «UNVERIFIED — <check> — <why> — <what stands in>».
     A second table under it, its header «| Test | Arrange | Act | Assert |», one row per test the Proof cells name: the
     name in backticks, what the test sets up, what it calls, and the assertion, in backticks (code S12): one expression that
     names every member of a set its requirement lists, and the order where order matters; no word «works», «correct»,
     «correctly», «properly», «valid», «succeeds», «fine» or «expected» outside the backticks (code S19). The negative half
     (zero calls, nothing written) is its own row. An amendment that changes behaviour adds or edits a row. -->

## REUSE
<!-- What was searched for first, and what is reused instead of written again (code-rules.md «Reuse is proved»). -->

## DELETED
<!-- What the change leaves unused and deletes, or «none — <why>» (code-rules.md «Nothing left unused after a change»). -->

## DONE WHEN
<!-- The observable conditions, numbered «1. …» and written before the two subsections, each naming on its own numbered line
     at least one P id of the Proof table («P1», «P2» …) and none that table lacks: the counts and measurements that say the lane is done, holding only what a lane runs in its worktree. Then
     the two subsections, in this order (codes S15, S16). -->

### Proof
<!-- One table, its header «| Proof | Command | Log | Expected line |», one row per proof: «P<k>» from P1, each once; the
     Command cell exactly one inline code span holding the exact command (a pipe in it written `\|`, a backtick in it fenced
     by a run of two, as «`` echo `x` ``»), the same command as the Checkpoint line of the slice it proves, which writes the
     pipe bare: «Checkpoint: `a | b`» is the cell `a \| b`; the Log cell one inline code span ending `.log`, each once;
     the Expected line the count, the exit code or the line the log must hold. -->

### Gate checks
<!-- «none — <why>» as its only line, or one table and no other, its header «| Gate check | Why the lane cannot run it |», one
     row per check only the gate can run (a live server, a render, another PC): both cells filled. -->

## RULES
<!-- The build step, the install, the language, and the sections of CLAUDE.md and `.claude/rules/code-rules.md` the lane is held to. The argue's amendments are
     written into the sections above before the coder starts, and the tail «## AMENDMENTS — …» keeps the record, each ruling
     one line «- A<k> … — weighed: <the other option> — checked: `<path>:<line>` or none — <why>» (code S20); a ruling during
     the run that adds a requirement goes to a carry lane. -->
