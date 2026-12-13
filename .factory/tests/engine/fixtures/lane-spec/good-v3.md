# Lane 9 — the version-3 plan the spec check accepts
<!-- spec-template: 3 -->

## STORY
No User Story (read 2026-11-13): the two rows are the check's own. Their criteria:
AC1. A plan that misses one of its eleven parts is refused.
AC2. A plan whose requirements carry no number is refused.
AC3. Every requirement names what proves it.

## CLARIFICATIONS
- 2026-11-13 Q: Which shape does a plan take? → A: The eleven sections of the template.

## GOAL
One plan, one shape: this file is the shape the version-3 check accepts, and every refusal case is one change away from it.

## FILES
- `.factory/tools/factory/nothing.py` (new) — [code] — the script the plan adds.
- `.factory/tests/engine/fixtures/lane-spec/excerpt.txt` — [fixture] — the file the two excerpts are read from.
Every other file is hands-off.

## CONTEXT
<!-- The eight subheadings of the template, filled. -->

### Locations
- `.factory/tests/engine/fixtures/lane-spec/excerpt.txt:2-3` — the first two lines of the excerpt.
- `.factory/tests/engine/fixtures/lane-spec/excerpt.txt:5` — its last line.
- `.factory/tools/factory/nothing.py` (new) — the script the plan adds.

### Current code
`.factory/tests/engine/fixtures/lane-spec/excerpt.txt:2-3`
```
first line of the excerpt
second line of the excerpt
```

`.factory/tests/engine/fixtures/lane-spec/excerpt.txt:5-5`
```
fourth line of the excerpt
```

### Signatures
```
def nothing(parts: int) -> int
```

### Reuse signatures
- `first line of the excerpt` — `.factory/tests/engine/fixtures/lane-spec/excerpt.txt:2`

### Pattern
- `.factory/tests/engine/fixtures/lane-spec/excerpt.txt:2-5` — four plain lines, one fact each.

### Edge cases
| Case | Input | Expected | Test |
|---|---|---|---|
| [empty] no parts | `0` | `0` | `Nothing.First` |
| [blank] a part made of spaces | `" "` | n/a — the plan counts parts and never reads their text | — |
| [unset] the count not given | no argument | `0` | `Nothing.Second` |
| [too large] more parts than the plan can hold | `10000` | refused with `S4` | `Nothing.SecondAgain` |
| [second caller] two checks of one plan at once | two runs | the same answer twice | `Nothing.Fourth` |
| [exists] the plan's file already there | its path | the file is read, not made again | `Nothing.Sixth` |
| [concurrent] two runs on one plan at the same moment | two processes | the same answer from each, in either order | `Nothing.Fourth` |
| [cancelled] the run stopped half-way | a signal | n/a — the check reads one file and writes nothing | — |
| [fails midway] the file ends inside a part | a cut file | n/a — the plan is read whole before any part is counted | — |
| [resumed] the check run a second time | the same file | the same output as the first run | `Nothing.Second` |
| [stale] the plan changed since the last run | an edited file | n/a — the plan is read afresh on each run | — |

### Do not
none — the fixture repeats no earlier lane's mistake.

### Baseline
| Proof | At baseline | Source |
|---|---|---|
| P1 | `0 failures` | `SCOUT.md — Baseline` |
| P2 | not run — the script does not exist before the lane | `SCOUT.md — Baseline` |

## REQUIREMENTS

### Slice 1 — the first three numbers
R1. The first requirement, with its own number: 1 part.
R2. The second requirement: 2 parts.
R2a. A letter variant of the second, counted with its number.
R3. The third requirement: 3 parts.
Checkpoint: `echo ok | grep -x ok`

### Slice 2 — the rest
R4. The fourth requirement: 4 parts.
R5. The fifth requirement: 5 parts.
R6. The sixth requirement: 6 parts.
R7. The seventh requirement: 7 parts.
Checkpoint: `python -I .factory/tools/factory/nothing.py --all`

## COVERAGE
| R | Criterion | Proof |
|---|---|---|
| R1 | AC1 | `Nothing.First` |
| R2 | AC2 | `Nothing.Second`, `Nothing.SecondAgain` |
| R2a | AC2 | `Nothing.SecondVariant` |
| R3 | AC3 | `nothing.check.py › the third case` |
| R4 | — | `Nothing.Fourth` |
| R5 | — | UNVERIFIED — the fifth part runs on another machine — no test of this repository reaches it — `Nothing.Fifth` reads the saved log instead |
| R6 | — | `Nothing.Sixth` |
| R7 | — | `Nothing.Seventh` |

| Test | Arrange | Act | Assert |
|---|---|---|---|
| `Nothing.First` | a plan of one part | the check runs on it | `0 failures` |
| `Nothing.Second` | a plan of two parts | the check runs on it | `exit 0` |
| `Nothing.SecondAgain` | the same plan, run a second time | the check runs on it again | `the same output as Nothing.Second` |
| `Nothing.SecondVariant` | the letter variant of the second part | the check runs on it | `exit 0` |
| `nothing.check.py › the third case` | a plan of three parts | the check runs on it | `exit 0` |
| `Nothing.Fourth` | a plan of four parts | the check runs on it | `4 requirement numbers` |
| `Nothing.Sixth` | a plan of six parts | the check runs on it | `6 requirement numbers` |
| `Nothing.Seventh` | a plan of seven parts | the check runs on it | `7 requirement numbers, 2 slices` |

## REUSE
Searched `.factory/tests/engine/fixtures/` for a plan to derive the cases from: none existed, so this one is written once
and `good.md` is its version-2 twin.

## DELETED
none — the fixture adds a file and leaves nothing unused.

## DONE WHEN
1. Both slices' checkpoints pass after the last edit: P1 and P2.
2. The check prints `spec-check: 0 failure(s)` for this file and exits 0: P2.

### Proof
| Proof | Command | Log | Expected line |
|---|---|---|---|
| P1 | `echo ok \| grep -x ok` | `p1.log` | the line `ok`, and the last line `exit=0` |
| P2 | `python -I .factory/tools/factory/nothing.py --all` | `p2.log` | the last line `exit=0` |

### Gate checks
none — a fixture lane: no screen, API or database is touched.

## RULES
Python 3 standard library only. The file is read by `.factory/tests/engine/lane_spec_cases.py` alone.

## AMENDMENTS — the fixture's one ruling
- A9 R1: the first requirement is kept as written — accepted. weighed: dropping it — checked: `.factory/tests/engine/fixtures/lane-spec/excerpt.txt:2`
