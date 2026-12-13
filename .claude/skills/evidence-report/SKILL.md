---
name: evidence-report
description: "RESULT · SCOPE · REUSE · CLEANUP · TESTS · MODELS · UNVERIFIED · RISKS, the one shape of a hand-off to people: TESTS with commands, exit codes, counts before and after and the tree id. Used at step 13 (Sync, verify and self-review); step 14 (Push and open the PR into sprint/07)."
---

# evidence-report

RESULT · SCOPE · REUSE · CLEANUP · TESTS · MODELS · UNVERIFIED · RISKS, the one shape of a hand-off to people: TESTS with commands, exit codes, counts before and after and the tree id; MODELS the model of each stage; a machine artifact (items.json, the critic's findings) keeps its own versioned schema and is cited by its digest; verify.json's digest and the claim generation go only into the publication record, never into the report verify.json attests, and the PR evidence is validated again at publication

## Who

everyone

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)
- Step 14 · Push and open the PR into sprint/07 (Developer 3 → Azure Repos → Pipelines)

## How

- factory evidence  (prints the TESTS lines from .verify/evidence.json)
- Write .verify/report.md in the eight sections RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS; pr-prep replaces TESTS with the evidence's own lines.
