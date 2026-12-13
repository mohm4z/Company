---
name: verify-report
description: "the qa-verifier checks each claim of the coder's evidence report against the disk, answering blocking, minor or note in a fixed JSON schema bound to the final report's digest, the tree, the base and the run ids. Used at step 13 (Sync, verify and self-review)."
---

# verify-report

the qa-verifier checks each claim of the coder's evidence report against the disk, answering blocking, minor or note in a fixed JSON schema bound to the final report's digest, the tree, the base and the run ids; on a defect it checks the case's failing run on the pre-fix revision and its passing run on the final tree, or the recorded exception

## Who

pr-reviewer · qa-verifier · security-reviewer · critic

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)

## How

- Read .verify/evidence.json: the tree must equal the tree being reviewed, every selected command exit 0 with a summary line; a defect's fail-first evidence names the test that failed before the fix.
- The verifier's brief is `PROMPT_VERIFY.md` beside this file. Only three things block (a requirement unmet; a COVERAGE test missing, failing, asserting less than its Assert cell or passing at the base where fail-first is asked; wrong behaviour the files show). A stale or missing log is rerun, one class at a time, and blocks only when that run fails. Paper issues are notes; a minor or a note never goes to a fix round.
- The verdict is one JSON object, the last in the answer: `{"artifact_type": "verify-verdict", "schema_version": 1, "item", "claimsChecked", "discrepancies": [{"claim", "found", "file", "severity"}], "missingFromReport", "verdict": "matches" | "matches-with-minor-gaps" | "does-not-match"}`; any other key is refused, and a number is never a boolean.
- A later round checks only the previous blocking items, the fix's changed lines and the claims that rely on them, and the fix report's closing run.
