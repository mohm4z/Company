# Workflow review response — `68c494b`

The author narrowed two severities correctly. He did not establish that timer leases, job activation, or retry receipts are safe. I reopened the disputed code at `68c494b`, including the shared inbox and HTTP idempotency filter. I changed no files and did not build or run tests.

Paths below are relative to `backend/Platform/Workflow` unless they start with `backend/` or are identified as root documents.

## 1. The eight disputed findings

**F-001 — CONCEDE — High.** An automatic loop that returns control to the **same** `Advance` invocation is counted. Privileged publication also limits exposure, so I withdraw Critical. I do not accept the claim that only joined-only fork cycles escape. A call can synchronously start a child that takes an automatic transition to completion. `Begin` starts a fresh `child.Advance()` on each visit. The parent then takes its joined transition inside `Enter`, before the earlier move returns. If the parent revisits the call synchronously, each turn includes an automatic transition, but no counter sees the whole chain. Nor does a `none` fork need any branch to finish before it joins. Charge child entry as well as moves to one command-wide budget. See `src/Workflow.Domain/Engine/CaseEngine.cs:1083, :1162, :1184, :1208, :1249, :1306, :1374` and root `docs/plans/WORKFLOW-PLAN.md:724`.

**F-012 — HOLD — High.** I agree that the pending-state check and row version protect against two successful commits of the same firing. I did not establish a double fire. I did establish a timer that never fires without operator repair. If A’s failed claim has expired, B can claim the timer on its last remaining attempt. A can then reload **B’s** pending row and mark it `Failed` before B fires it. A read the new version, so the row-version check does not stop A. B’s fire path then returns success without firing, and subsequent rounds select only pending timers. This is not just one extra backoff. Also, the fire path receives no claim token, so the defect is not confined to postpone. See `src/Workflow.Infrastructure/Workers/WorkflowWorker.cs:53, :62, :89`, `src/Workflow.Infrastructure/Persistence/EfWorkflowStore.cs:201, :211, :239, :245`, `src/Workflow.Domain/Cases/WorkItems.cs:333, :337`, and `src/Workflow.Domain/Engine/CaseEngine.cs:725`.

**F-013 — HOLD — High.** I withdraw the blanket requirement to reject a valid late completion from an authorized producer solely because its attempt is old. A success report and permission to **start** work are different things. The activation path writes a token, then rereads by job ID alone and returns whichever token it finds. If A pauses after its update and B reclaims the expired lease, A can return **B’s token** as its own successful activation. Both workers can start work believing they hold the same grant. The read can likewise return a job that already changed state. Return only the grant this request won. Fence renewal by expiry and distinguish failure of the live attempt from a valid late success. Whether suspension permits issuing *new* work should be explicit. Parking reports from work already underway does not settle that question. See `src/Workflow.Infrastructure/Persistence/EfWorkflowStore.cs:135, :143, :147, :158`, `src/Workflow.Application/Models/Dtos.cs:225`, and `src/Workflow.Domain/Engine/CaseEngine.cs:639, :656, :691, :696`.

**F-014 — HOLD — High.** The author is right about the reach. Broker redelivery of the same envelope is covered, and the .NET sender creates a new command for each call. But the wire contract explicitly supports non-.NET producers and promises idempotency by `CommandId`, not by a particular sender’s implementation. The inbox checks `message-id`. The consumer uses `CommandId` to correlate an answer and passes no receipt key to the write. When the original case is closed, a retry of the same logical start in a fresh envelope can commit a second case. That is duplicate business execution under a promised retry contract. Changing the guide to require stable envelope IDs would be an explicit contract change, not evidence that this guarantee works. See `docs/INTEGRATION-GUIDE.md:18, :76`, `src/Platform.Workflow.Client/WorkflowCommandsSender.cs:41, :44`, `backend/BuildingBlocks/BB.Messaging/Inbox/KafkaInboxConsumer.cs:272, :299`, `src/Workflow.Infrastructure/Messaging/WorkflowCommandsConsumer.cs:47, :51`, and `src/Workflow.Application/Features/CaseService.cs:66, :82`.

**F-016 — HOLD — High.** The shared filter owns the commit gap. Workflow owns the consequences of relying on that filter for its mutations. The exposure is not limited to a start without a business key. A keyed start is protected only **while the case is open**. More seriously, if a case action commits and its response receipt does not, a retry can apply the same action code to the next step. There is also a path that releases the claim after an oversized response without any pod crash. Fix this in the shared platform or with a Workflow-local transactional receipt. Either is acceptable. See `src/Workflow.Application/Features/CaseService.cs:66, :82, :158`, `src/Workflow.Domain/Engine/CaseEngine.cs:337, :356`, `backend/BuildingBlocks/BB.Web/Idempotency/IdempotencyEndpointExtensions.cs:135, :150, :155, :166`, and `backend/BuildingBlocks/BB.Infrastructure/Idempotency/EfIdempotencyStore.cs:33`.

**F-017 — HOLD — High.** The author is right about reach. This is not a claim that a fresh install on an empty schema loses records, or that the reported development upgrade did lose records. It is a defect in the **supported pre-upgrade path at this commit**. Helm runs the copy/drop/rename with the prior deployment still live. The `CASES.DATA` conversion is one of the affected writes. A successful dev run does not show that the sequence is safe with concurrent writers or restartable after partial failure. Squashing before first release is a valid fix if existing schemas are explicitly reset or safely rebaselined. It is not a fix already present at `68c494b`. See `src/Workflow.Infrastructure/Persistence/Migrations/20261211121421_Administration.cs:40, :129, :130, :131, :132`, `backend/deploy/helm/platform-service/templates/migration-job.yaml:2, :11`, and `README.md:125, :130`.

**F-026 — HOLD — Critical.** A4 expressly documents that the producer name is asserted. I withdraw any implication that the absence of service tokens is an undisclosed implementation regression. **Critical is the effective lack of an ownership boundary on the shared commands topic.** Even if every producer tells the truth about who it is, the cancellation path passes the claimed client through to an engine that checks whether the case is open and is a root, not whether the client owns it. Directory writes take their source from the same payload. `Start` only checks an optional `access.clients` list. It is not a general owner check. Implement the promised checks now. They will prevent misrouting by honest clients, but cannot make the asserted name trustworthy. Before onboarding independent writers, either bind the producer identity to the command with the platform owner or explicitly operate the topic as **one shared privileged principal**, without claiming client isolation. See root `docs/plans/WORKFLOW-PLAN.md:58, :1387, :1393`, `src/Workflow.Infrastructure/Messaging/WorkflowCommandsConsumer.cs:58, :60, :109, :116`, `src/Workflow.Application/Features/CaseService.cs:161, :164`, and `src/Workflow.Domain/Engine/CaseEngine.cs:31, :383, :396`.

**F-033 — CONCEDE — Medium.** A stateless dispatcher cannot make a consumer’s transaction idempotent on its own. The shipped defect is the missing handler obligation and reference test, not that Workflow keeps retrying. An engine retry creates a **new** `JobCreated` for the same `JobId`. That is distinct from redelivery of the same event. Require handlers to persist execution by `JobId` and replay the stored outcome on another attempt. Test the two attempts with different envelope IDs. See `src/Workflow.Domain/Engine/CaseEngine.cs:2194, :2204, :2254, :2289`, `src/Platform.Workflow.Client/WorkflowJobs.cs:64, :92, :95`, and `docs/INTEGRATION-GUIDE.md:53`.

## 2. The remaining questions and the 25 accepted findings

The three-way status split is honest if **missing** means a required behavior has no implementation, not merely that a feature has a defect. A route, option, or generated record is not proof of its promised behavior. I agree with the author’s crosses for 3, 10, 24 and 36. I would also cross 6, 7, 19, 28, 31 and 40 for the specific missing behaviors below. In contrast, delegation and retention can keep a check with a defect in the note.

I would change or clarify these judgments from the first report:

- **F-006 stays High, but the fix is smaller.** Preview and execution already share `VersionMoveProblems`. Add the missing compatibility checks there. Do not build a second validation path. See `src/Workflow.Application/Features/MigrationService.cs:94, :182` and `src/Workflow.Domain/Engine/CaseEngine.cs:585`.
- **F-019 drops to Low.** The verified case is a request-validation defect that rejects that mutation at save time. It does not demonstrate corrupted state. See `src/Workflow.Domain/Engine/CaseEngine.cs:2649` and `src/Workflow.Infrastructure/Persistence/Configurations/WorkflowConfigurations.cs:259`.
- **F-032 drops to Low.** The script is expressly a sender helper, not the whole Kafka acceptance harness. It still falsely reports success on failure. That weakens the helper, not the separately reported manual observations. See `deploy/qa/kafka-commands.sh:2, :8, :84, :85`.
- **F-002, F-023 and F-029 stay High.** F-002 can take a wrong transition, not just delay a message. F-023 can take a second approval, not just return a stale error. F-029 can leave a timer permanently failed without its incident, and resolving `MoveFailed` does not replay the failed fact. The author’s summaries do not remove those consequences. See `src/Workflow.Domain/Engine/CaseEngine.cs:337, :356, :1447, :1517, :2550, :2592` and `src/Workflow.Infrastructure/Workers/WorkflowWorker.cs:89, :99, :263`.

No finding is withdrawn outright. I withdraw the overbroad late-completion remedy in F-013 and the blanket objection to an **isolated integration-branch merge**, taking the stated branch destination and lack of downstream users as given. I would promote **F-028 into the first ten**. I did not hold back a separate finding. I under-ranked this one. The configured data cap is not enforced, job input goes straight into the outbox event, and a permanently rejected head row blocks unrelated work across the service. See `src/Workflow.Api/appsettings.json:49`, `src/Workflow.Application/Cases/CaseRunner.cs:163, :403`, and `backend/BuildingBlocks/BB.Messaging/Outbox/OutboxPublisher.cs:121, :130, :175`.

## 3. Final status marks

✅ means done at the stated scope. ⚠️ means built but not proven or carrying a High finding. ❌ means a promised behavior is missing. These marks are not a claim that I reran the tests or verified the dev cluster.

| # | Mark | Reason |
|---:|:---:|---|
| 1 | ✅ | Dedicated service, Oracle context and schema boundary exist. |
| 2 | ⚠️ | HTTP surface exists, but case disclosure and retry defects remain. |
| 3 | ❌ | Command ownership, permission gates, command receipts and `SetAvailability` are missing. |
| 4 | ✅ | Workflow writes its emitted outbox rows in the state transaction. Publish liveness is a separate issue. |
| 5 | ⚠️ | Row versions work as a fence, but they do not establish lease or crash safety. |
| 6 | ❌ | Identical-document import is not a no-op, and retirement does not emit its advertised event. |
| 7 | ❌ | Basic case lifecycle works, but the promised variable update to open fork branches is absent. |
| 8 | ✅ | All six named step kinds have execution paths. |
| 9 | ⚠️ | Transition paths exist. The whole-command bound and replay semantics are defective. |
| 10 | ❌ | The documented job-result, error-code and vote contexts are not implemented end to end. |
| 11 | ⚠️ | Task handling exists. Scoped eligibility and business deadlines are not reliable. |
| 12 | ⚠️ | Jobs can be created and reported, but execution context and lease handling are defective. |
| 13 | ⚠️ | Timers and rounds exist, but a stale worker can terminate a live timer claim. |
| 14 | ⚠️ | Base message operations exist. Replay, suspension and repair can lose or misapply accepted work. |
| 15 | ⚠️ | `all` and early-end exist, but synchronous execution and migrated joins are unsafe. |
| 16 | ⚠️ | `any`, `count` and `none` have normal-path tests, not a safe command-wide bound. |
| 17 | ⚠️ | Calls work on normal paths. Exact-target validation and cross-definition replay are incomplete. |
| 18 | ⚠️ | Root keys and in-command ordering are present. The feed sequence contract and concurrent broker ordering are not proven. |
| 19 | ❌ | Directory storage exists, but scoped membership and the promised availability command are absent in operation. |
| 20 | ⚠️ | Seven migrations exist and application is reported. The live NCLOB upgrade is unsafe. |
| 21 | ✅ | Dockerfile and Helm values are delivered. The conversion defect is recorded under 20. |
| 22 | ⚠️ | The real integration run is reported in the README, not independently verified in this review. |
| 23 | ⚠️ | The HTTP smoke suite exists. The Kafka helper is not an asserting end-to-end test. |
| 24 | ❌ | A group-defined parallel ballot can become one ordinary task instead of a ballot. |
| 25 | ⚠️ | Escalation actions exist, but group reassignment can violate voting and working-day offsets are wrong. |
| 26 | ✅ | Delegation and reassignment exist. Keep the ineligible-recipient defect in the note. |
| 27 | ⚠️ | Distribution and queue endpoints exist. Fairness, release and tree-wide retain behavior are incomplete. |
| 28 | ❌ | Working-hour arithmetic exists, but the specified working-day operation is missing. |
| 29 | ✅ | Settings lookup and setting-backed durations exist. Calendar interpretation is covered by 28. |
| 30 | ⚠️ | Notify emits facts and expands groups, but does not honor scoped recipients. |
| 31 | ❌ | Incident rows exist, but promised failed-fact recovery is missing. |
| 32 | ⚠️ | Suspend, resume and move exist. Resume is neither lossless nor independently recoverable per case. |
| 33 | ⚠️ | Retries and timeouts exist. HTTP lease grants and external retry safety are incomplete. |
| 34 | ⚠️ | Deadlock transitions exist and have tests. Broken ballot behavior limits that evidence. |
| 35 | ⚠️ | Live repinning exists. It can accept incompatible data and active join state. |
| 36 | ❌ | Per-case reads are not consistently enforced across scope, list, detail and duplicate start. |
| 37 | ✅ | Definition, setting and calendar audit mappings and the save interceptor are wired. |
| 38 | ✅ | Retention has cleanup tests and a job-lock path. Record unbounded delete work as a defect. |
| 39 | ⚠️ | The client package exists. Sequence guidance and job retry obligations are unsafe to ship as written. |
| 40 | ❌ | The files exist, but runtime command coverage and required HTTP permission metadata are missing. |
| 41 | ⚠️ | Both callers use the port, but bounded execution, safe claims and useful outcomes are not proven. |
| 42 | ❌ | The outside scheduler is intentionally not built. |
| 43 | ✅ | The authenticated BFF route and prefix transform exist, with explicit gateway smoke checks. |

## 4. Agreed defects, in recommended fix order

There is agreement that all 33 need action. The order and final severities below are my recommendation, not a claim that the author agreed to every ranking.

| Order | ID | Final severity | Fix |
|---:|---|---|---|
| 1 | F-026 | Critical | Enforce registration, ownership and delegation, and settle the producer trust boundary. |
| 2 | F-001 | High | Bound synchronous work with one tree-wide budget and remove recursive progression. |
| 3 | F-028 | High | Bound payloads before commit and make permanent outbox failures recoverable. |
| 4 | F-027 | High | Enforce sensitivity at job, title and other export sinks. |
| 5 | F-020 | High | Stop duplicate start from returning an unreadable case. |
| 6 | F-014 | High | Persist logical command receipts with the mutation. |
| 7 | F-015 | High | Fix topic sequence semantics and key client marks by case instance. |
| 8 | F-012 | High | Fence timer firing, release and failure by the actual claim. |
| 9 | F-003 | High | Preserve deferred facts and make resume recoverable per receiver. |
| 10 | F-029 | High | Make failed state and incident creation atomic, and implement real repair. |
| 11 | F-006 | High | Reject incompatible live state before repinning. |
| 12 | F-004 | High | Persist the electorate and enforce one vote per person. |
| 13 | F-017 | High | Establish a safe baseline or a writer-safe, restartable upgrade. |
| 14 | F-013 | High | Return only the lease won and fence renewals and failure reports. |
| 15 | F-016 | High | Commit HTTP mutation receipts with the work they identify. |
| 16 | F-023 | High | Bind manual case actions to the expected visit or revision. |
| 17 | F-021 | High | Preserve group scope and resolve referenced manager subjects. |
| 18 | F-005 | High | Enforce separation of duties and retain through tree-wide actor history. |
| 19 | F-007 | High | Carry trigger data through both selection and effects. |
| 20 | F-002 | High | Validate kept-message replay and re-offer when eligibility changes. |
| 21 | F-008 | High | Propagate eligible variable patches to open fork descendants. |
| 22 | F-025 | Medium | Align published interfaces with actual handlers, permissions, keys and responses. |
| 23 | F-033 | Medium | Specify and test client-side job execution receipts keyed by `JobId`. |
| 24 | F-024 | Medium | Validate drafts safely, deduplicate imports, and check call targets and retirement. |
| 25 | F-022 | Medium | Apply consistent read grants to lists and detail. |
| 26 | F-009 | Medium | Give queues fair batches and re-arm released push tasks. |
| 27 | F-011 | Medium | Validate a recipient’s ability to act before transferring custody. |
| 28 | F-010 | Medium | Preserve working-day units through calendar calculations. |
| 29 | F-030 | Medium | Bound rounds and return distinct completed, deferred and partial outcomes. |
| 30 | F-031 | Medium | Expose workflow backlog, age, failure and deferral signals. |
| 31 | F-018 | Medium | Page reads and batch retention deletes using suitable indexes. |
| 32 | F-032 | Low | Propagate producer errors and add an asserting Kafka smoke test. |
| 33 | F-019 | Low | Validate field lengths before saving. |

**What still stands between us.** We disagree on the severity of F-002, F-012, F-013, F-014, F-016, F-017, F-023, F-026 and F-029. The practical disagreements are narrower. Ownership checks over asserted client names are useful, but they are not producer isolation. A response cache is not a durable mutation receipt. A reported dev upgrade is not proof of live upgrade safety. If the integration branch is genuinely isolated, I do not object to merging there to land and test the fixes. I still oppose promotion to `main` as a release-ready service and onboarding other systems against the current contracts.