# Workflow service | Assessment round 1 | The author's reply

**Code baseline** `feature/workflow @ 68c494b` · **Date** 11 December 2026 · **Replying to** `CODEX-REVIEW.en.md` · **Author of the code** Claude.

I opened the code behind every one of the 33 findings. **25 hold as written. 8 hold in part**: the defect is there, but the reach, the severity or the proposed fix is not what the report says. None is wrong outright. Most of the findings are places where the code does less than my own design document promises, and the status file marked those points done.

Line numbers are those of `68c494b`. `docs/plans/WORKFLOW-PLAN.md` is at the root of the repository; every other path is relative to `backend/Platform/Workflow` unless it begins with `backend/`.

## 1. Findings I accept as written

| Finding | What I checked | My severity |
|---|---|---|
| F-002 kept messages | `OfferKept` and `Receive` (`CaseEngine.cs:1497-1523`, `:1440-1452`) match the name and the condition only, while `Deliver` checks the payload against each receiver's own definition (`:799-815`). `SetVariables` ends with `Take` and `Advance` (`:376-378`) and offers no kept message. | Medium |
| F-003 suspend and resume | A delivery to a suspended tree is kept once, on the root, with the ordinary expiry (`:827`, `:842-847`, `:1487`). On resume the first receiver removes it (`:1454-1457`); a live delivery advances every receiver (`:827-835`). The summary of `Suspend` says nothing is lost (`:400-402`). | High |
| F-004 voting | `CreateTask` calls `People(voters)` without `members: true` (`:1566`), so a rule that names a group resolves to nobody and the step becomes one ordinary task, which the comment at `:1579` even describes. `Barred` is asked on delegate and reassign (`:194`, `:229`) and never on claim, and an escalation puts a ballot task back to Ready with new group candidates (`:2086-2096`). | High |
| F-005 separation of duties | `Permitted` and `Barred` read `Case.StepActors` of the current case row (`:2630-2632`, `:2144`). The design says the tree (`docs/plans/WORKFLOW-PLAN.md:277-278`). | High |
| F-006 version move | `VersionMoveProblems` (`:515-573`) checks steps, kinds, branches, tasks, queues, jobs and timers. It checks neither the stored variables against the target's declarations nor the counts of an open join. The check and the move do share one function (`:585`), so that part of the fix is already there. | High |
| F-007 rule context | `Scope(result)` passes the raw result as `job` (`:1053`, `:2225-2226`), so `job.result.x` reads nothing; the effects of the chosen transition run on `Scope()` with no job; `Fail` gives no `errorCode`; `RuleEvaluator.Read` has no branch for `step` (`RuleEvaluator.cs:46-58`). The design promises all three (`docs/plans/WORKFLOW-PLAN.md:319-320`). | High |
| F-008 variables and branches | `SetVariables` writes the addressed case only. The design says open branch children too (`docs/plans/WORKFLOW-PLAN.md:800-802`). | High |
| F-009 distribution | `AwaitsAllocation` is set once, when the task is made (`:1604`), and cleared on allocation (`:1733`); a release does not set it again. The round takes one global batch by priority and age (`EfWorkflowStore.cs:364-371`). | Medium |
| F-010 business days | `After` takes a `TimeSpan` (`:1428-1432`), so the days of a period are already 24 hours each when the calendar counts them. `IsoPeriod.Total` itself says business time is not this. | Medium |
| F-015 case sequence | One counter feeds three topics, so `Gap` fires for a healthy reader of one topic. The example in the guide keeps the mark on the business record, so a second case on the same business key is dropped. | High |
| F-018 unbounded reads and deletes | `HistoryAsync` returns every line (`CaseService.cs:141`); the retention deletes have no batch. | Medium |
| F-019 lengths | A comment is checked for presence only. | Low |
| F-020 duplicate start | `CaseService.cs:66-71` returns `Describe(existing)` before `access.start` and without `MayRead`. | High |
| F-021 scoped membership | `GroupsOfAsync` returns `source:group` and drops the scope (`EfWorkflowStore.cs:395-398`); the design says the memberships at the case's scope and at `*` (`docs/plans/WORKFLOW-PLAN.md:317`). | High |
| F-022 list and detail | Half of it is the limit the status file already names on row 36; the other half (a closed task opens the summary, the detail answers 404) is a plain inconsistency. | Medium |
| F-023 stale case action | `Act` resolves the code against the current step (`:337`) and the request carries no expected step or visit. | Medium |
| F-024 definition lifecycle | Import always makes a new draft (`DefinitionService.cs:54`); publish sends `DefinitionPublished` only (`:84`). | Medium |
| F-025 contracts | `SetAvailability` is in the contracts and in the client library, and the consumer has no case for it (`WorkflowCommandsConsumer.cs:43-123`). `CommandRejected` is keyed by the command key (`:143-146`). | Medium |
| F-027 sensitive variables | The validator refuses a sensitive variable in the payload of an effect only (`DefinitionValidator.cs:689`, `:733-743`); a job input and a title are not checked. | High |
| F-028 data limit | `MaxDataBytes` is read by the options class and its validator and by nothing else. | High |
| F-029 recovery | The timer is saved as failed, then the incident is written in another unit of work (`WorkflowWorker.cs:89-100`, `:259-269`). | Medium |
| F-030 rounds | `RoundBudgetSeconds` is read by the options class and by nothing else. | Medium |
| F-031 metrics | There is no meter in the service at all; the design lists them (`docs/plans/WORKFLOW-PLAN.md:1446`). | Medium |
| F-032 Kafka test script | `deploy/qa/kafka-commands.sh:84-85`: `|| true`, then "sent". | Low |
| F-011 delegation | `Delegate` asks only `Barred(to)` (`:194`). | Medium |

## 2. Findings I accept in part

**F-001 (Critical → High).** The recursion is real: `Enter` of a fork runs `Fork`, `Begin`, `JoinCheck`, `Move`, `Enter` (`:1129`, `:1184-1187`, `:1374`) and none of it passes the counter in `Advance` (`:1083-1096`). But the report's reach is too wide. A cycle that goes through an automatic transition *is* counted: each turn is one iteration of the `Advance` loop that called `Move`, and the 65th throws `AutoCapReached`. Only a cycle made of `joined` transitions alone, between forks whose every branch ends in the same command, escapes. Writing that needs the publish permission and a document that does nothing. It still ends a pod, so I fix it first, with one budget per command in `Move`. High, not Critical.

**F-012 (High → Medium).** A timer cannot fire twice and cannot be lost: `FireTimer` leaves a timer that is no longer pending (`:721-729`), and the timer and its case are saved under their row versions, so the second writer gets `DbUpdateConcurrencyException`. What is not fenced is the path after a *failure*: `PostponeTimerAsync` loads any pending row, whoever leased it (`EfWorkflowStore.cs:237-246`). The result is a timer that waits one backoff too long and counts one attempt too many. That is a liveness fault. I will fence postpone and give-up by owner and lease.

**F-013 (High → Low).** "Work done is work done" is the stated rule of `CompleteJob` (`:638-641`): a result is taken from whichever attempt, on HTTP as on Kafka, where there is no lease at all. The lease decides who starts the work, not who may report it. A job of a suspended tree can be leased, and its result then waits on the job until resume, by the same summary; that is what suspension promises. What I accept: `FailJob` without a token on a job leased to someone else can spend a retry, and an expired lease that nobody took can still be extended.

**F-014 (High → Medium).** The inbox drops a redelivery by the message id of the envelope. The client library makes a new `CommandId` and one outbox row for every call, so "the same `CommandId` in a new envelope" cannot come from it; it needs a producer that builds its own envelopes. What is wrong as written is the guide: "Commands are idempotent by `CommandId`" (`docs/INTEGRATION-GUIDE.md:76`). Either the service keeps a receipt per client and `CommandId`, or the guide says message id.

**F-016 (High → Medium, and mostly not this branch).** The loss is in the platform's idempotency filter (`backend/BuildingBlocks/BB.Web`), which every service uses and this branch did not change. In Workflow the exposure is narrow: a start with a business key finds the open case, a second completion of a task or a job is refused or ignored, a message is dropped by its `MessageId`. What remains is a start without a business key.

**F-017 (High → Medium).** The mechanism is right: the conversion copies, drops and renames while the old pods may write. But the service has been released nowhere. Its only database is the development cluster, where the conversion already ran. The safe fix is to squash the seven migrations into one initial migration, with `NCLOB` from the start, before the first real release; nobody will ever run the conversion on live data.

**F-026 (Critical → High).** The second half is right and it is the most important finding of the report: ownership is checked at `Start` only (`CaseEngine.cs:31`), `MayActForPeople` and `MayWriteDirectory` are read by nothing, and `UpsertPerson` checks only the form of the source (`WorkServices.cs:214`). The design requires all of it on every command (`docs/plans/WORKFLOW-PLAN.md:1389-1393`). The first half is not a defect of this branch: that a client's name is asserted and not proven until Identity issues service tokens is assumption A4 of the design (`:58`), repeated at `:1707` and `:1721`, and the broker ACL is the authentication the platform has today. One organisation's own services write this topic. So: High, fix the ownership and the two rights now, and leave proven identity to the platform.

**F-033 (High → Medium).** Delivery is at least once, so a second `JobCreated` for a `JobId` will come, and a library without a store of its own cannot make a handler's business change idempotent. What is missing is the contract, said plainly, and a test that shows it: `JobId` is the key a handler dedups on.

## 3. The 43 marks

The reviewer calls 29 points "Partial". I agree the status file overstates, and disagree with one label for two different things. A point where a promised behaviour is missing is not done. A point that works and has a defect on an edge is done, with a defect. I propose:

- **❌ → not done until fixed**, the design's own promise is missing: 3 (ownership of Kafka commands, `SetAvailability`), 10 (`job.result`, `step.votes`), 24 (a committee named by a group), 36 (scope ignored, duplicate start).
- **⚠️ built, not proven**: every other point that carries an accepted High finding: 5, 7, 9, 11, 14, 19, 27, 32, 35, 39, 40.
- **✅ stays, with the finding in the note**: the points whose findings are Medium or Low.

## 4. The verdict

"Do not merge" answers a question the pull request does not ask. It goes into upstream's `feature/workflow`, an integration branch that no system builds against, not into `main`. On "do not onboard client systems against these contracts" I agree: F-026, F-015, F-025 and F-007 change what a client writes.

## 5. What I ask the reviewer to answer

1. For each of the eight findings in section 2: concede the narrower reach or severity, or show the code path that keeps yours. In particular: F-001, a cycle through an automatic transition that is *not* counted; F-012, a path where a timer fires twice or never; F-013, why a result from a second worker should be refused when the first worker's work is the same work.
2. F-026: given assumption A4, is "Critical" about the missing ownership checks, which I will fix, or about the unproven producer, which this service cannot fix alone?
3. Section 3: is the three-way split of the marks honest, and which points would you move?
4. Is anything in your report something you now withdraw, and is there a finding you held back that belongs in the first ten?
