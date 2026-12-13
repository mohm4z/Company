---
name: acceptance-proof
description: "each Given/When/Then run, with counts. Used at step 13 (Sync, verify and self-review); step 17 (Internal verification on Test: the DB slice); step 19 (Their PRs take their turns; each owner proves on Test); step 20 (The integrated walkthrough on Test finds a Bug); step 21 (Bugfix: the short loop back, then the walkthrough passes); step 24 (SIT: engineering tests the pinned candidate)."
---

# acceptance-proof

each Given/When/Then run, with counts

## Who

pr-reviewer · qa-verifier · security-reviewer · critic

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)
- Step 17 · Internal verification on Test: the DB slice (Developer 3 + qa-verifier (on Test))
- Step 19 · Their PRs take their turns; each owner proves on Test (Team Lead → Pipelines → Test; Developers 1 and 2 verify)
- Step 20 · The integrated walkthrough on Test finds a Bug (Developers 1, 2, 3 + BA on Test)
- Step 21 · Bugfix: the short loop back, then the walkthrough passes (Developer 3 → critic (the hunt) → pr-reviewer (refutes) → PR → Team Lead + the blind pr-reviewer → Test → the walkthrough again)
- Step 24 · SIT: engineering tests the pinned candidate (Team Lead + Developers 4 and 5 + qa-verifier)

## How

- For each AC-n, name the scenario and the executed test or the .verify/<run-id>/ artifact that proves it.
