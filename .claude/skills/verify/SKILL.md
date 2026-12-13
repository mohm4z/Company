---
name: verify
description: "runs the one verify command and reports the counts. Used at step 13 (Sync, verify and self-review); step 21 (Bugfix: the short loop back, then the walkthrough passes); step 26 (The prerelease fix on release/1.8 makes v1.8-rc.2)."
---

# verify

runs the one verify command and reports the counts; its tests come from the factory CLI's test-select (the changed projects, those that depend on them and the consumers its impact rules name: configuration-selected implementations, generated clients and shared fixtures; the guard tests always where their applicability predicate holds; everything when a path maps to nothing or the impact is uncertain), and a protected full-suite run on the exact tree, reused only for an identical tree and suite identity (the factory release, the suite definition, the guard manifest's digest), gates the sprint's integration PR and every release or hotfix promotion

## Who

everyone

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)
- Step 21 · Bugfix: the short loop back, then the walkthrough passes (Developer 3 → critic (the hunt) → pr-reviewer (refutes) → PR → Team Lead + the blind pr-reviewer → Test → the walkthrough again)
- Step 26 · The prerelease fix on release/1.8 makes v1.8-rc.2 (Team Lead → Developer 2 → PR into release/1.8 → rc.2; forward-port to main)

## How

- factory verify --base <the item's base SHA from the session binding>
- Report the counts it prints; never re-type them. A test command with no readable summary is not green.
