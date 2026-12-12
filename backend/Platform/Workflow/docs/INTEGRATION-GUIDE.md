# Using the Workflow service from another system

The Workflow service is a platform service: it runs every process of every system, and no system deploys its own
copy. A system reaches it in two ways, and most use both:

- **Kafka**, for what must happen with the system's own change: starting a case, answering a job, pushing people.
  The command leaves through the system's outbox, in the transaction of its own change.
- **HTTP**, for what a person does on a screen: listing tasks, claiming, acting, reading a case and its history.
  The screens call the service through the gateway (`/api/workflow/v1/...`) with the person's token.

The two descriptions a system builds against are in `docs/api/`:

| File | What it describes | Held true by |
|---|---|---|
| `openapi.json` | Every HTTP endpoint, with its request, its answers and its permission | `OpenApiFileTests` (it is what the service answers at `/openapi/v1.json`) |
| `asyncapi.json` | The five topics, every event and command with its schema and a sample | `AsyncApiFileTests` (it is written from `Workflow.Contracts`) |

A system that is not written in .NET generates its HTTP client from `openapi.json` and reads and writes the
messages of `asyncapi.json`. A .NET system of this platform uses the two libraries below.

## What a system references

| Layer of the system | References | Gets |
|---|---|---|
| Application | `Workflow.Contracts` | the records, `WorkflowTopics`, `WorkflowKeys`, the `WorkflowCommands` factories |
| Infrastructure, Api | `Platform.Workflow.Client` | `IWorkflowCommands`, `WorkflowEventReader`, `CaseSeqGuard`, `IWorkflowJobHandler`, `WorkflowJobDispatcher`, `AddWorkflowClient` |

Nothing else of the service may be referenced. The client library brings no engine code, no EF Core and no Kafka
client (`ClientPackageTests` holds that).

## The steps

1. **Register.** The platform administrator adds `Workflow:Clients:<code>` to the service: `<code>` is the
   `owner` of the system's definitions (lowercase, 2 to 30 characters). `MayActForPeople` lets its commands name
   the acting person; `MayWriteDirectory` lets it push people. The system's Kafka user gets Write on
   `workflow.commands.v1` and Read on the event topics.
2. **Register the client** in the host: `services.AddWorkflowClient("<code>")`.
3. **Push people** the processes need (groups, managers) with `IWorkflowCommands.UpsertPerson`, and absences with
   `SetAvailability`.
4. **Ship the definition.** The pipeline posts the JSON document to `POST /v1/definitions` and publishes
   it (`POST /v1/definitions/{id}/publish`). An unchanged document creates no version.
5. **Start a case** in the same save as the system's own record:

   ```csharp
   var commandId = workflow.StartCase("buying.order", order.Number, variablesJson, actingUserId: user.Id);
   await db.SaveChangesAsync(ct);   // the order and the command leave together
   ```

   `businessKey` is the system's own identifier of the record: a second start with the same key while the first
   case is open is refused, so a redelivery starts nothing twice.
6. **Show the work.** The screens list `GET /v1/tasks?view=mine` and `view=available`, show each task's offered
   actions, and post `claim`, `complete`, `release`, `delegate`. What is offered is what is accepted.
7. **Do jobs.** One `IWorkflowJobHandler` per job type; the system's consumer on `workflow.jobs.v1` hands each
   `JobCreated` to `WorkflowJobDispatcher.DispatchAsync`, which sends `CompleteJob` or `FailJob` through the
   outbox. A handler is one short transaction; longer work answers `WorkflowJobResult.Deferred()` and sends the
   result later with `IWorkflowCommands.CompleteJob`, echoing `CommandKey`, `JobId` and `Attempt`. A worker that
   prefers HTTP uses `/v1/jobs/activate`, `complete`, `fail`, `extend` instead.
8. **React to events.** The consumer on `workflow.cases.v1` reads with `WorkflowEventReader` and updates the
   system's record, for example from `CaseCompleted.Outcome`:

   ```csharp
   if (WorkflowEventReader.TryRead<CaseCompleted>(eventType, payload, out var completed)
       && CaseSeqGuard.Check(checkpoints.Read(completed.CaseId, WorkflowTopics.Cases), completed.CaseSeq) != CaseSeqVerdict.Drop)
   {
       order.Close(completed.Outcome);
       checkpoints.Write(completed.CaseId, WorkflowTopics.Cases, completed.CaseSeq);
   }
   ```

   `CommandRejected` carries the `CommandId` of a command the service refused, with the codes of the reasons: numbered
   `WFL` (or `PLT`) codes such as the one of `Client.NotOwner`, the same codes the HTTP API answers with
   ([ERROR-CATALOG.md](../../../../docs/reference/ERROR-CATALOG.md)). React to a code through its meaning, never to its
   English text. A job's own `errorCode` (`FailJob`) is process data of your definition, not one of these codes.
9. **Operate.** The system's owner watches the incidents of its definitions (`GET /v1/incidents`), and plans
   versions and the move of running cases (`POST /v1/migrations`) with the process owner.

## Rules that keep it correct

- The commands topic is shared by trusted producers. A registration authorizes the declared client and its targets. Provision broker write access only to identities trusted to assert those names.
- Persist a worker's business effect and its unique JobId receipt in the same local transaction. Redelivery or another attempt of that JobId reuses the recorded result. Keep the outcome available until the reply has been published from the outbox.
- Keep each consumer checkpoint per case ID and topic. Commit it together with the consuming business operation. Reusing a business key starts a different case with independent sequence numbers.

During a rolling upgrade an older writer can still advance the shared sequence. The next upgraded writer starts all three streams above that high-water mark. Consumers should retain their existing checkpoint, accept forward jumps during this window and refetch any state affected by a gap. Once all old writers drain, each stream advances independently.

For example, a billing handler can reserve a primary key on `BILLING_WORKFLOW_RECEIPTS(JOB_ID)` before writing its ledger. In a single transaction:

1. Insert the job ID. If that insert loses a unique-key race, roll back the attempt, reload the committed receipt and use its saved result.
2. Apply the billing change, serialize the outcome and update the receipt with the outcome. Enqueue the Workflow reply in billing's transactional outbox. Use a stable completion command ID for that job.
3. Commit and acknowledge the incoming delivery. A crash before commit leaves the receipt, ledger and reply pending together for retry. A crash after commit leaves the reply available to the outbox publisher. A later attempt reads the recorded outcome. A financial operation that spans multiple distinct jobs also needs its own business uniqueness constraint.

- Delivery is at least once in both directions. Commands are idempotent by `CommandId`; events are dropped by
  `message-id` (the platform inbox) or by `CaseSeq`.
- The Kafka key of every command of one case is `WorkflowKeys.Case(definitionKey, businessKey)`: the commands of
  one case keep their order. Events echo it as `CommandKey`.
- A reader skips an `event-type` it does not know: a newer service may send more.
- Variables and payloads are JSON objects; the definition declares what it reads.
