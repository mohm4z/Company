---
name: scope-check
description: "nothing outside the item. Used at step 13 (Sync, verify and self-review)."
---

# scope-check

nothing outside the item

## Who

pr-reviewer · qa-verifier · security-reviewer · critic

## Used at

- Step 13 · Sync, verify and self-review (Developer 3 + critic (the hunt) + pr-reviewer + qa-verifier)

## How

- factory scope-check --base <base>
- Any file outside the item's paths or on a protected path fails the lane.
