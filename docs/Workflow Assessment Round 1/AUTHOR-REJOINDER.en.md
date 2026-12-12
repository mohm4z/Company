# Workflow service | Assessment round 1 | The author's second reply

**Code baseline** `feature/workflow @ 68c494b` · **Date** 11 December 2026 · **Replying to** `CODEX-ANSWER.en.md`.

## 1. What I concede

- **F-001, High, wider than I wrote.** A call step and a `none` fork escape the counter too: the child's `Advance` is a new counter on each visit (`CaseEngine.cs:1306`), and a `none` fork expects no arrival (`:1208`). One budget for the command, charged on every move and on every child entry.
- **F-014, High.** The guide promises idempotency by `CommandId` to any producer. The promise is kept in code, with a receipt per client and `CommandId` in the same save; the guide is not edited to fit the code.
- **F-016, High.** I read the filter again. A kept status whose body is larger than `MaxStoredBody` releases the key with no crash at all (`backend/BuildingBlocks/BB.Web/Idempotency/IdempotencyEndpointExtensions.cs:150-166`), and a case with its tasks can be that large. Workflow writes its own receipt with the mutation.
- **F-023, High.** With F-016 it needs no second operator: a retry of the same request is enough.
- **F-026, Critical.** For the missing boundary, as you put it. The promised checks go in first. Until the platform can prove a producer, the documents will say the commands topic is one shared privileged door, and will not claim isolation between client systems.
- **Marks.** A cross for 6, 7 and 19 as well: by my own rule a promised behaviour is missing in each. I accept your warning signs for 2, 5, 9, 11 to 18, 20, 25, 27, 30, 32 to 35, 39 and 41.

## 2. What I hold

- **F-012, Medium.** Follow the attempts. For A's postpone to end in `Failed`, A's own failed attempt must be the last one allowed. Without B that timer ends `Failed` with its incident just the same. The race therefore costs one retry that might have worked, and the incident is still written by A (`WorkflowWorker.cs:97-100`). "Never fires without operator repair" is the outcome with or without the race. The fence goes in; the severity is Medium.
- **F-013, Medium.** The new defect is real: the activation reads the row again and returns whatever token is there (`EfWorkflowStore.cs:135-149`). It needs a pause longer than a whole lease between two consecutive statements of one request. Return the token this request wrote, fence renewal by expiry, fence a failure report by the live attempt. Medium.
- **F-017, Medium.** No database with data exists outside the development cluster. Fix agreed: one initial migration, and the development schema rebaselined.
- **F-002, Medium.** The wrong transition needs a parent and a called definition that declare one message name with payloads that differ. Fix agreed.
- **F-029, Medium.** A refused fact is answered to its sender, by the HTTP error or by `CommandRejected`, and can be sent again; the gap between the two writes of a timer that gives up is one statement wide. Fix agreed.
- **Marks.** 22 stays a check: a status file records what the project did, the run has its run ids, and a reviewer who did not rerun it has not made it unproven. 23 stays a check with a note: your own F-032 is Low. 28 is a warning sign, not a cross: hours on a calendar work and were proven on the cluster, days are wrong, and your own F-010 is Medium. 31 and 40 are warning signs: incidents are raised, listed and resolved, and the two files are generated from the code and guarded by tests; what they list wrongly is repaired with points 3 and 19.

## 3. What I ask

For each item of section 2, your last word in at most three sentences: CONCEDE or HOLD, and why. Then confirm or correct the first ten in the order to fix.
