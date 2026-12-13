# Lane 8 — the short plan the spec check accepts
<!-- spec-template: 2 -->

## STORY
No User Story (read 2026-11-13): one row of the check's own. Its criterion:
AC1. A plan of six requirements or fewer needs no slices.

## CLARIFICATIONS
none

## GOAL
A plan the check accepts, short enough to need no slices.

## FILES
New: `.factory/tools/factory/nothing.py`. Changed: none.

## CONTEXT
<!-- Every location is new, so «Current code» holds no excerpt and this fixture reads no file: the checks that copy the
     kit into a scratch tree of their own (work-dir, make-lane-flow-rows) give it to lane_spec.py there. -->

### Locations
- `.factory/tools/factory/nothing.py` (new) — the script the plan adds.

### Current code

### Signatures
none — the script declares no function.

### Reuse signatures
none — nothing of its kind exists yet.

### Pattern
none — the first script of its kind.

### Edge cases
| Case | Input | Expected | Test |
|---|---|---|---|
| [empty] no input | nothing | n/a — the script takes no input | — |
| [blank] a blank input | n/a | n/a — the script takes no input | — |
| [unset] no setting | nothing | n/a — the script reads no setting | — |
| [too large] a very large input | n/a | n/a — the script takes no input | — |
| [second caller] two runs at once | two runs | the same answer twice | `Nothing.Second` |
| [exists] the output already there | its path | it is overwritten with the same answer | `Nothing.First` |

### Do not
none — no earlier lane touched these files.

## REQUIREMENTS
R1. The first requirement: 1 part.
R2. The second requirement: 2 parts.

## COVERAGE
| R | Criterion | Proof |
|---|---|---|
| R1 | AC1 | `Nothing.First` |
| R2 | — | `Nothing.Second` |

| Test | Arrange | Act | Assert |
|---|---|---|---|
| `Nothing.First` | one requirement | the check runs on it | `0 failures` |
| `Nothing.Second` | two requirements | the check runs on it | `0 failures` |

## REUSE
Searched `.factory/tests/engine/fixtures/` for a short plan: `good.md` is the long one, and this is its short twin —
the lane folders of `argue.check.sh` and `make-lane-flow-rows.check.py` are given this file, not a spec of their own.

## DELETED
none — nothing becomes unused.

## DONE WHEN
1. `python -I .factory/tools/factory/lane_spec.py` on this file prints `spec-check: 0 failure(s)` and exits 0.

## RULES
Python 3 standard library only.
