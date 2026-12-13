---
name: refute-findings
description: "the pr-reviewer answers each code-hunt finding confirmed, refuted with evidence, or unresolved. Used at step 13 (Sync, verify and self-review); step 21 (Bugfix: the short loop back, then the walkthrough passes)."
---

# refute-findings

the pr-reviewer answers each code-hunt finding confirmed, refuted with evidence, or unresolved; an unresolved material one goes to a test or to the lead, never dropped

## Who

pr-reviewer · qa-verifier · security-reviewer · critic

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)
- Step 21 · Bugfix: the short loop back, then the walkthrough passes (Developer 3 → critic (the hunt) → pr-reviewer (refutes) → PR → Team Lead + the blind pr-reviewer → Test → the walkthrough again)

## How

- Work only inside the session's binding (the item, its paths, its profile); the guard refuses the rest.
- Mark every open point [NEEDS CLARIFICATION: ...]; a guess never stands in for a person's answer.
- A hand-off to people uses the evidence shape: RESULT, SCOPE, REUSE, CLEANUP, TESTS, MODELS, UNVERIFIED, RISKS.
- The burden of proof differs by source: a verifier's blocking item is refuted only on evidence and stands when unsure; a hunt finding is refuted when unsure. A standing item (an unrefuted verify item or an unrefuted in-scope hunt finding) goes to the fix round.
- The answer is one JSON object, the last in the answer: `{"artifact_type": "refute-verdicts", "schema_version": 1, "item", "findings": <n>, "verdicts": [{"index": 1, "verdict": "confirmed" | "refuted" | "unsure", ...}]}` — one verdict for each finding, indexes 1..n exactly once.
- The method is `.claude/skills/fp-check/SKILL.md`, read by path.
