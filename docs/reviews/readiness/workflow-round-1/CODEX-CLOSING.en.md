## Final decisions

- **F-012 — HOLD — High.** Once B owns the claim, A’s expired claim must not spend the last attempt. `EfWorkflowStore.cs:239, :245` lets A do exactly that, and `CaseEngine.cs:726` then makes B’s firing a no-op. The incident in `WorkflowWorker.cs:97, :99` records the failure but does not restore the attempt that B could have completed.
- **F-013 — HOLD — High.** The race does not require a full lease interval between statements. `WorkServices.cs:175, :187` calculates expiry once for the batch, so a later grant can already be expired when written. `EfWorkflowStore.cs:143, :147` can then return another worker’s token as this request’s grant, allowing both workers to start the same business work.
- **F-017 — CONCEDE — Medium.** Given the stated development-only footprint, a clean initial migration and an explicit development rebaseline are proportionate. The copy/drop/rename in `20261211121421_Administration.cs:129, :130, :131, :132` remains unsafe for a rolling upgrade of a schema whose data must be preserved.
- **F-002 — HOLD — High.** The cross-definition mismatch is only one failure mode. Even in a single case, a variable update can make a kept message eligible without offering it, and the background pass ignores messages already attached to a case. A valid accepted message can expire while the case waits for it. See `CaseEngine.cs:376, :378, :1513` and `EfWorkflowStore.cs:253`.
- **F-029 — HOLD — High.** A sender can resubmit a rejected fact, but a failed timer has no sender. `EfWorkflowStore.cs:246` commits the terminal state before `WorkflowWorker.cs:263` writes the incident, and `:267` logs a failed incident write without retrying it. That can leave a non-firing timer with no incident to resolve.
- **22 — CONCEDE — ✅.** The mark records a development-cluster run, not independent certification or proof of production safety. `README.md:125, :130, :134` records the runs.
- **23 — CONCEDE — ✅ with a note.** The row explicitly covers manual smoke testing, and `README.md:127, :128` records observed Kafka outcomes. Keep the note that `kafka-commands.sh:84, :85` does not assert delivery and can falsely report success.
- **28 — CONCEDE — ⚠️.** Working-hour arithmetic exists, so a cross overstates the gap. `CaseEngine.cs:1428, :1431, :1795` still flattens a business day into 24 working hours.
- **31 — HOLD — ❌.** Incident CRUD and some repairs exist, but recovery of a fact that failed is promised and missing. `CaseEngine.cs:2550, :2592` can mark `MoveFailed` resolved without replaying the fact that raised it.
- **40 — HOLD — ❌.** The files exist, but the missing runtime contract checks are not fixed by implementing ownership and availability. `OpenApiFileTests.cs:41` compares generated metadata, and `AsyncApiFileTests.cs:62` builds from the record catalog, not the handlers or publishers. Neither catches the advertised channel key differing from the key actually used for `CommandRejected` in `WorkflowCommandsConsumer.cs:145`.

## First ten in fix order

| Order | Finding | Final severity | Fix |
|---:|---|---|---|
| 1 | F-026 | Critical | Enforce Kafka command ownership and state the producer trust boundary. |
| 2 | F-001 | High | Put all synchronous engine work under one command-wide budget. |
| 3 | F-028 | High | Enforce payload limits before commit and contain permanently rejected outbox rows. |
| 4 | F-027 | High | Keep sensitive variables out of jobs, titles and other export paths. |
| 5 | F-020 | High | Stop duplicate start from returning cases the caller cannot read. |
| 6 | F-014 | High | Commit logical Kafka command receipts with the mutation. |
| 7 | F-015 | High | Fix topic sequence semantics and key consumer marks by case instance. |
| 8 | F-012 | High | Fence timer firing, release and failure by the actual claim. |
| 9 | F-003 | High | Preserve deferred deliveries and make resume recoverable per receiver. |
| 10 | F-029 | High | Commit terminal timer failure with its incident and implement failed-fact recovery. |