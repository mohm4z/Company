# Recipe L. Using the Workflow engine from a service

For a feature that **starts a workflow case, lets people work its human tasks, or handles a workflow job or event**.
This is integrating with the engine; changing the engine itself is contributing to `backend/Platform/Workflow` and
follows [WORKFLOW-PLAN.md](../../../../docs/plans/WORKFLOW-PLAN.md).

Sources, in this order:

- [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](../../../../backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md):
  the steps and the correctness rules (this recipe applies them to our layers).
- [`docs/api/openapi.json`](../../../../backend/Platform/Workflow/docs/api/openapi.json) (HTTP, held true by
  `OpenApiFileTests`) and [`docs/api/asyncapi.json`](../../../../backend/Platform/Workflow/docs/api/asyncapi.json) (the five
  topics and every message, held true by `AsyncApiFileTests`).
- [WORKFLOW-STATUS.md](../../../../docs/status/WORKFLOW-STATUS.md): before you rely on a capability, check its row. ⚠️ means built but not
  proven, ❌ means planned; say in the PR which ones your feature depends on.

Steps:

1. **References by layer.** Application → `Workflow.Contracts` (records, `WorkflowTopics`, `WorkflowKeys`, the
   `WorkflowCommands` factories). Infrastructure and Api → `Platform.Workflow.Client` (`IWorkflowCommands`,
   `WorkflowEventReader`, `CaseSeqGuard`, `IWorkflowJobHandler`, `WorkflowJobDispatcher`, `AddWorkflowClient`). Nothing
   else of the Workflow service (rule 2.3).
2. **Registration.** The platform administrator adds `Workflow:Clients:<code>` (the `owner` of your definitions); the
   host calls `services.AddWorkflowClient("<code>")`. The service's `KafkaUser` gets `Write` on `workflow.commands.v1`,
   `Read` on each event topic it consumes, and its consumer group (messaging-integration.md «Kafka topics»).
3. **Definition.** The pipeline posts the JSON definition to `POST /v1/definitions` and publishes it; it is not created
   by hand in an environment.
4. **Start a case with the business change.** The use case calls an Application port (`I<Thing>Workflow`, implemented
   in `Infrastructure/AntiCorruptionLayer/Workflow/` with `IWorkflowCommands.StartCase(...)`) **before**
   `SaveChangesAsync`: the command is an outbox row, so the record and the command commit together or not at all.
   `businessKey` is the record's own identifier; a second start for an open case is refused, so a redelivery never
   starts twice. A refused command comes back as `CommandRejected` with its `CommandId`.
5. **Human tasks.** Screens list and act on tasks through the gateway (`/api/workflow/v1/tasks`, `claim`, `complete`,
   `release`, `delegate`) with the user's token. Generate the client from Workflow's document: its entry in
   `frontend/orval.config.ts` is still commented out, and enabling it is part of the first such screen. Show only the
   actions a task offers.
6. **Jobs.** One `IWorkflowJobHandler` per job type; the service's consumer on `workflow.jobs.v1` passes each
   `JobCreated` to `WorkflowJobDispatcher.DispatchAsync`, which sends `CompleteJob` / `FailJob` through the outbox. In
   **one** local transaction: insert a receipt keyed by `JobId` (unique), apply the business effect, store the outcome on
   the receipt and enqueue the reply. A redelivery or another attempt with that `JobId` finds the receipt and resends the
   stored outcome instead of repeating the effect. Longer work answers `WorkflowJobResult.Deferred()` and completes
   later with `IWorkflowCommands.CompleteJob`, echoing `CommandKey`, `JobId` and `Attempt`.
7. **Events.** The consumer on `workflow.cases.v1` (or `workflow.tasks.v1`) is a `KafkaInboxConsumer` (duplicates
   dropped by message id) and reads with `WorkflowEventReader`; unknown event types are skipped. Keep a checkpoint per
   **case id and topic**: check it with `CaseSeqGuard.Check(...)`, and write the new `CaseSeq` in the same transaction
   as the business change. During a rolling upgrade of Workflow, accept forward jumps and refetch what a gap may have
   changed (INTEGRATION-GUIDE "Rules that keep it correct").
8. **Tests.** The use case enqueues the start command in the same save; a job handled twice applies its effect once; an
   event with an old `CaseSeq` is dropped; the contract samples of the events you read exist (`EventContractTests`
   covers `Workflow.Contracts`).
