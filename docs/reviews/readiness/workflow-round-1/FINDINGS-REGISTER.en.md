# Workflow service | Assessment round 1 | Findings register

**Code baseline** `feature/workflow @ 68c494b` · **Date** 11 December 2026 · **Reviewer** Codex (`gpt-6.2-sol`, reasoning effort `xhigh`), read-only · **Author of the code** Claude.

This is the result of the review and of the argument that followed it. The documents of the argument are beside this file, in the order they were written:

1. `REVIEW-BRIEF.en.md`: what the reviewer was asked.
2. `CODEX-REVIEW.en.md`: the reviewer's report, 33 findings.
3. `AUTHOR-REPLY.en.md`: the author checked every finding in the code; 25 accepted as written, 8 in part.
4. `CODEX-ANSWER.en.md`: the reviewer conceded two points and held six, with new evidence.
5. `AUTHOR-REJOINDER.en.md`: the author conceded four more and held five.
6. `CODEX-CLOSING.en.md`: the reviewer's last word.

## The outcome in a few lines

- **All 33 findings are real and all 33 need a fix.** No finding was withdrawn. The reviewer changed no file and ran nothing; the author opened the code behind each finding.
- **Final severities: 1 Critical, 17 High, 11 Medium, 2 Low, and 2 where only the severity is still disputed** (the reviewer says High, the author says Medium; the fix is agreed).
- **The status file overstated.** It showed 42 of 43 points done. After the review: 11 done, 23 built and not proven, 9 not done. Three promised behaviours that had no row were added to the status file as points 44 to 46.
- **What the service is today:** it runs, it passed its 836 tests and its cluster test, and the paths those tests take are sound. It is not ready for a client system to build on, because several findings change what a client writes (F-026, F-014, F-015, F-007, F-025).
- **The pull request** goes to an integration branch that no system builds against. The reviewer withdrew his objection to that merge and keeps his objection to onboarding client systems. The author agrees with both.

## The findings, in the order to fix

Paths are relative to `backend/Platform/Workflow/src` unless they begin with `backend/` or `docs/`. Lines are those of `68c494b`; where the author's reply cites no line of its own, the line is the reviewer's. "Points" are the rows of `docs/status/WORKFLOW-STATUS.md`.

| Order | Finding | Severity | Where | What is wrong | Fix | Points |
|---:|---|---|---|---|---|---|
| 1 | F-026 | Critical | `Workflow.Infrastructure/Messaging/WorkflowCommandsConsumer.cs:37-123`, `Workflow.Domain/Engine/CaseEngine.cs:31` | A Kafka command is applied to any case, job or person whoever sends it. Ownership is checked at start only; `MayActForPeople` and `MayWriteDirectory` are read by nothing. | Enforce the design's rules on every command (`docs/plans/WORKFLOW-PLAN.md:1389-1393`). Until the platform can prove a producer, say in the documents that the commands topic is one shared privileged door. | 3, 19 |
| 2 | F-001 | High | `Workflow.Domain/Engine/CaseEngine.cs:1083-1096`, `:1184-1187`, `:1306`, `:1374` | Joins and child entries run outside the counter of automatic steps. A published definition whose forks or calls join back at once recurses until the pod ends. | One budget for the whole command, charged on every move and every child entry. | 9, 15, 16 |
| 3 | F-028 | High | `Workflow.Application/Configuration/WorkflowOptions.cs:159`, `Workflow.Application/Cases/CaseRunner.cs:403` | `MaxDataBytes` is never enforced. One event too large for the broker stops the outbox for every case. | Enforce the limits before the save; set aside an outbox row the broker will never take. | 4, 45 |
| 4 | F-027 | High | `Workflow.Domain/Definitions/Validation/DefinitionValidator.cs:689`, `:733-743` | A sensitive variable is refused in the payload of an effect only. It can leave in a job input and in a task title. | Check every place a value leaves the service. | 46 |
| 5 | F-020 | High | `Workflow.Application/Features/CaseService.cs:66-71` | A second start with a business key returns the open case in full, to a caller who may not read it. | Check the start right first; answer with the identifier only when the caller may not read. | 2, 36 |
| 6 | F-014 | High | `WorkflowCommandsConsumer.cs:47-51`, `backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md:76` | The guide promises idempotency by `CommandId`; the service drops repeats by the envelope's message id only. | A receipt per client and `CommandId`, written in the same save. | 3 |
| 7 | F-015 | High | `Workflow.Domain/Engine/CaseEngine.cs:2817-2818`, `Platform.Workflow.Client/CaseSeqGuard.cs`, the guide `:62-66` | One counter feeds three topics, so a healthy reader sees gaps. The guide's example drops the result of a second case on a business key. | One sequence per case and topic; the mark of a consumer is kept per case. | 18, 39 |
| 8 | F-012 | High (reviewer) · Medium (author) | `Workflow.Infrastructure/Persistence/EfWorkflowStore.cs:237-246`, `Workflow.Infrastructure/Workers/WorkflowWorker.cs:89-100` | After a failure, a pod whose lease ran out can postpone or fail a timer another pod has claimed. No timer fires twice. | Fence fire, release, postpone and give-up by the claim. | 5, 13, 41 |
| 9 | F-003 | High | `Workflow.Domain/Engine/CaseEngine.cs:827-847`, `:1454-1457`, `:1487` | A message delivered to a suspended tree is kept once with the ordinary expiry; on resume one receiver takes it and the others miss it. | Keep what arrived per receiver with no expiry; make resume recoverable case by case. | 14, 32 |
| 10 | F-029 | High | `EfWorkflowStore.cs:246`, `WorkflowWorker.cs:259-269`, `CaseEngine.cs:2550-2592` | A timer is saved as failed before its incident is written; resolving `MoveFailed` only closes it, against `docs/plans/WORKFLOW-PLAN.md:854-862`. | One unit of work for the failure and its incident; resolve applies what was parked. | 13, 14, 31 |
| 11 | F-006 | High | `CaseEngine.cs:515-573` | A move to a new version checks steps and work items, not the stored variables against the target, nor an open join. | Add both checks to the one function the preview and the move already share. | 15, 16, 35 |
| 12 | F-004 | High | `CaseEngine.cs:1566`, `:1579`, `:2086-2096` | A committee named by a group becomes one ordinary task; after an escalation a person can vote twice. | Expand the group to its people when the step is entered; one vote per person. | 24, 25, 34 |
| 13 | F-013 | High (reviewer) · Medium (author) | `EfWorkflowStore.cs:122-161`, `Workflow.Application/Features/WorkServices.cs:175-187` | An activation can return the token of another worker; an expired lease can be extended; a failure report needs no token. A late *completion* stays accepted, by agreement. | Return the token this request wrote; fence renewal by expiry and failure by the live attempt. | 5, 12, 33 |
| 14 | F-016 | High | `backend/BuildingBlocks/BB.Web/Idempotency/IdempotencyEndpointExtensions.cs:150-166` | The platform filter forgets a key when the answer is large or the pod ends after the save, so a retry runs again. Shared code, not changed by this branch; Workflow relies on it. | A Workflow receipt written with the mutation. | 2, 5 |
| 15 | F-023 | High | `CaseEngine.cs:329-359` | A case action names a code only; a late request takes the same code at the next step. | The request carries the step visit it was made for. | 2 |
| 16 | F-021 | High | `EfWorkflowStore.cs:395-398`, `:478-486` | The scope of a membership is dropped, so a person of unit A matches a scoped rule on a case of unit B. A manager named through case data is not loaded. | Carry the scope to every match; load the people a rule refers to. | 11, 19, 30, 36 |
| 17 | F-005 | High | `CaseEngine.cs:2630-2632`, `:2144` | `notActorOf` and `retainFrom` read one case row, not the tree, against `docs/plans/WORKFLOW-PLAN.md:277-278`. | A ledger of actors for the tree. | 27 |
| 18 | F-007 | High | `CaseEngine.cs:1053`, `:2225-2226`, `Workflow.Domain/Engine/RuleEvaluator.cs:46-58` | `job.result.*`, `job.errorCode` and `step.votes.*` do not read what the design says they read. | One context per trigger, carried through the choice and the effects. | 9, 10, 12, 34 |
| 19 | F-002 | High | `CaseEngine.cs:376-378`, `:1440-1452`, `:1497-1523` | A kept message is offered without the check a live delivery makes, and is not offered again when a variable makes it fit; it can expire while the case waits for it. | The same check for both; offer again when the variables change. | 9, 14, 17 |
| 20 | F-008 | High | `CaseEngine.cs:362-380` | A variable update does not reach the open branches, against `docs/plans/WORKFLOW-PLAN.md:800-802`. | Write to the open branch children and let them move. | 7 |
| 21 | F-017 | Medium | `Workflow.Infrastructure/Persistence/Migrations/20261211121421_Administration.cs:129-132` | The change to `NCLOB` copies, drops and renames while old pods may write. No database with data exists outside development. | One initial migration before the first release; rebaseline the development schema. | 20 |
| 22 | F-025 | Medium | `WorkflowCommandsConsumer.cs:43-123`, `:143-146`, `docs/api/` | `SetAvailability` is advertised and sent, and no handler takes it; `CommandRejected` uses another key than the channel says; the HTTP file names no permission. | Make the two files follow the handlers; implement availability or remove it. | 2, 3, 19, 40 |
| 23 | F-033 | Medium | `Platform.Workflow.Client/WorkflowJobs.cs:84-95` | A retry of a job reaches the handler again and nothing tells the handler to dedup by `JobId`. | State the rule and add a test of two attempts. | 33, 39 |
| 24 | F-024 | Medium | `Workflow.Application/Features/DefinitionService.cs:34-84` | The same document imported twice makes two drafts; a retired version sends no event; a call to a version that does not exist passes publish. | Compare the hash, send the event, check the exact target. | 6, 17 |
| 25 | F-022 | Medium | `CaseService.cs:100-130`, `:244-251` | The list and the detail disagree on who may read a case. | One set of read rules for both. | 36 |
| 26 | F-009 | Medium | `EfWorkflowStore.cs:364-371`, `CaseEngine.cs:1604`, `:1733` | One full queue can fill every batch of the distribution round; a released push task is not given out again. | A share per queue; mark the task again on release. | 27 |
| 27 | F-011 | Medium | `CaseEngine.cs:175-197` | A task can be delegated to a person who may take none of its actions. | Check the recipient before the handover. | 26 |
| 28 | F-010 | Medium | `CaseEngine.cs:1428-1432`, `Workflow.Domain/Rules/IsoPeriod.cs` | A business day counts as 24 working hours. | Keep days as days until the calendar counts them. | 11, 25, 28 |
| 29 | F-030 | Medium | `WorkflowWorker.cs:49-105`, `WorkflowOptions.cs:190` | `RoundBudgetSeconds` is never read; a round that found the lock held answers like an empty one. | Bound each round; answer completed, deferred or partial. | 41 |
| 30 | F-031 | Medium | the whole service | No meter exists; the design lists them (`docs/plans/WORKFLOW-PLAN.md:1446`). | The meter `Company.Workflow` with the listed measures. | 44 |
| 31 | F-018 | Medium | `CaseService.cs:141`, `EfWorkflowStore.cs:489-521` | The history of a case comes whole; the retention deletes have no batch. | Page the history; delete in batches by an indexed column. | 7, 38 |
| 32 | F-032 | Low | `backend/Platform/Workflow/deploy/qa/kafka-commands.sh:84-85` | The helper says "sent" when the send failed. | Pass the failure on; add a check of the answer. | 23 |
| 33 | F-019 | Low | `CaseEngine.cs:2649` | A comment longer than its column is refused by the database, not by validation. | Check lengths at the door. | 2 |

## The marks after the review

✅ done at the stated scope · ⚠️ built, not proven: it carries an open High finding, or gives a wrong result in ordinary use · ❌ a promised behaviour is missing, or not built.

| Mark | Count | Points |
|---|---:|---|
| ✅ | 11 | 1, 4, 8, 21, 22, 23, 26, 29, 37, 38, 43 |
| ⚠️ | 24 | 2, 5, 9, 11, 12, 13, 14, 15, 16, 17, 18, 20, 25, 27, 28, 30, 32, 33, 34, 35, 39, 40, 41, 46 |
| ❌ | 11 | 3, 6, 7, 10, 19, 24, 31, 36, 42, 44, 45 |

Points 44 (metrics), 45 (limits on the size of data) and 46 (sensitive variables never leave the service) are new: the design promises them and the status file had no row for them.

## What is still disputed

- **F-012 and F-013**: the reviewer holds High, the author Medium. The fix is the same either way.
- **Point 40** (the OpenAPI and AsyncAPI files): the reviewer marks it ❌, because the tests compare the files with generated metadata and not with the handlers; the author marks it ⚠️, because the files exist, are generated from the code and are guarded against drift, and what they list wrongly is finding F-025.

## What the review did not cover

The reviewer read the engine, the write and read paths, the migrations, the worker, the API registrations and targeted tests. He did not read every one of the 281 files, did not build, and did not run a test or the cluster. His findings are conclusions from the code; the author confirmed each one by reading the same code, and ran none of the failure scenarios either.
