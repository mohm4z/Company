---
name: regression-select
description: "the cases the change can reach. Used at step 25 (QA tests the candidate and blocks it); step 27 (QA clears rc.2; UAT: the users record, the business owner signs); step 28 (Pre-production: regression, the performance result, the rehearsal); step 33 (If production breaks: the hotfix path from the tag)."
---

# regression-select

the cases the change can reach

## Who

QA engineer (in their own session); the qa-verifier calls e2e-run and regression-select

## Used at

- Step 25 · QA tests the candidate and blocks it (QA Engineer + qa-verifier)
- Step 27 · QA clears rc.2; UAT: the users record, the business owner signs (QA Engineer + qa-verifier (e2e-run, regression-select) → Business users + Business Owner + business-analyst)
- Step 28 · Pre-production: regression, the performance result, the rehearsal (Team Lead + QA Engineer + Developer 5 + lead-assistant)
- Step 33 · If production breaks: the hotfix path from the tag (Team Lead → Developer 1 → release/1.8 → v1.8.1, the stages scaled; Business user 1 runs the fix's UAT script, the Business Owner signs)

## How

- factory test-select --base <base>
- The selection is the impact rules' answer; add tests, never remove them.
