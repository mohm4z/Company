---
name: e2e-run
description: "the Playwright suite with traces. Used at step 25 (QA tests the candidate and blocks it); step 27 (QA clears rc.2; UAT: the users record, the business owner signs)."
---

# e2e-run

the Playwright suite with traces

## Who

QA engineer (in their own session); the qa-verifier calls e2e-run and regression-select

## Used at

- Step 25 · QA tests the candidate and blocks it (QA Engineer + qa-verifier)
- Step 27 · QA clears rc.2; UAT: the users record, the business owner signs (QA Engineer + qa-verifier (e2e-run, regression-select) → Business users + Business Owner + business-analyst)

## How

- Run the Playwright suite against the environment named in the brief; output under .verify/<run-id>/ only.
- Measuring a render: read positions, sizes and computed styles only after the first painted frame and after every transition ends. `getBoundingClientRect` before the first animation frame returns pre-layout positions (everything at the origin); a value read in the same script that changed `location.hash` is the value from before the event; two animation frames plus 60 ms is shorter than a 180 ms transition (a contrast of 4.28:1 at rest read 1.81:1 mid-travel), and a theme swapped in the same synchronous block returns the other theme's tokens. Wait for the `transitionend` of the element, or the transition's declared duration, then read.
