---
name: perf-workload
description: "the budget as a number with its load and data shape. Used at step 5 (The SA designs the solution); step 24 (SIT: engineering tests the pinned candidate); step 28 (Pre-production: regression, the performance result, the rehearsal)."
---

# perf-workload

the budget as a number with its load and data shape

## Who

SA

## Used at

- Step 5 · The SA designs the solution (Solution Architect + solution-architect + security-reviewer + business-analyst (domain-check of the design, read-only))
- Step 24 · SIT: engineering tests the pinned candidate (Team Lead + Developers 4 and 5 + qa-verifier)
- Step 28 · Pre-production: regression, the performance result, the rehearsal (Team Lead + QA Engineer + Developer 5 + lead-assistant)

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.

## A load run and its verdict

- **The verdict ladder**, best first: PASS · SCALED (a run at reduced load) · UNVERIFIED with its reason · FAIL. Each verdict is earned by a named check: PASS only at the full load and data shape of the budget, with every percentile within its target.
- **A scaled run is never PASS.** It reports its scale («at 25 % of the target load») and its numbers, and the budget stays UNVERIFIED until a full run.
- **Restore and prove.** A run that changes data restores it afterwards and proves the restore with a check (a row count, a checksum) in the report.
- **A sentinel secret.** The harness's self-test plants a known fake secret in its configuration and proves it appears in no output, log or report.
- **Fail-closed configuration.** The harness's configuration reader refuses an unknown key and a prototype key (`__proto__`, `constructor`) instead of ignoring it.
- **Deterministic randomness.** The load generator is seeded, and the seed is in the report, so a run can be repeated.
