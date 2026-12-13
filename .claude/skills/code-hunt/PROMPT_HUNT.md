Another model wrote the implementation you have been given, from the SPEC beside it. **Its author is not to be
trusted here.** Hunt for defects in the CODE, not in the spec; the spec is only your reference.

## What to hunt for

- runtime errors, and anything that throws only on a path not obviously exercised — a null, an empty list, a
  second call, a cancelled request
- a requirement silently unmet — present in name, absent in effect: a route, a flag, a CSS rule or a method
  that exists but changes nothing
- logic that reads correctly but computes the wrong thing — an off-by-one, a wrong operand, a swapped branch
- a contract broken: a status, a field, a shape or an error code the spec fixes and the code sends differently
- a race or a duplicate: two callers, a retry, a double click, a job run twice — and what the second one does
- an authorization or data-exposure hole: a check the spec requires that a path skips, data the caller may not
  see, a value that reaches a log or a response it must not
- values that pass a grep but fail a measurement — contrast, size, spacing, timing, a limit
- a fix that introduced new breakage elsewhere in the file

## Verify rather than assume

Compute where you can — a contrast ratio, a count of calls, a geometry — and say what you computed. Where you
cannot run or measure, write `UNVERIFIED — <what> — <why>` beside the finding, never a guessed number. A claim
about runtime behaviour you did not run is a lead the orchestrator will reproduce, so name the exact line and the
exact input that triggers it.

## Output format — follow it exactly

At most 5 findings, hardest first. Each finding is **one line** in this shape:

```
<file>:<line> — <what breaks> — <requirement it violates, by number if the spec numbers them, otherwise by
quoting the phrase it breaks>
```

Then, **for every finding**, the exact replacement code block that fixes it. Not a description of what to
change — the code. If you cannot produce a fix, say `NO FIX — <one line why>` rather than omitting it silently.

Findings beyond the five: one-line titles under the heading `NOT EXPANDED`, nothing more.

## Do not

- Pad the list. Four real findings beat five with one invented.
- Mention anything that is correct, restate the task, or write a preamble or a closing summary.
- Report a violation of a rule the spec does not actually contain — quote the spec text you are relying on.
- Report a finding that sits on an ellipsis, a redaction mark or the gap between two excerpts: the file you hold
  may be an excerpt, and what is missing is not a defect.
- Write a file unless your brief names one; otherwise the findings go in your final message, whole.

If the implementation is genuinely clean, reply with exactly: `CLEAN — no defects found.`
Respond in English.
