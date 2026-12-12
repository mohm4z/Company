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
| `openapi.json` | Every HTTP endpoint, with its request, its answers (the problems 400, 404 and 409 included) and its permission (`x-required-permissions`, and the last sentence of the description) | `OpenApiFileTests` (it is what the service answers at `/openapi/v1.json`) |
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

   The service applies a command only when its `Client` is registered and owns what the command names: the
   definition's `owner` is the client, or the definition lists it under `access.clients`. A case named by its id
   is judged on the definition of the root of its tree; a job on the definition of the case it belongs to. A
   client without `MayActForPeople` is heard without the person it names; one without `MayWriteDirectory`
   writes no people. Everything else is answered with `CommandRejected` (`Workflow.Client.Unknown`,
   `Workflow.Client.NotOwner`).

   What the service cannot do yet is prove who wrote a command: the client name is what the producer wrote in
   it. Until the platform issues an identity to each service, the commands topic is one shared privileged door,
   and the rule above protects against a mistake, not against a producer that lies about its name. Give Write on
   the topic only to systems that are trusted with every case.
2. **Register the client** in the host: `services.AddWorkflowClient("<code>")`.
3. **Push people** the processes need (groups, managers) with `IWorkflowCommands.UpsertPerson`. Absences and
   deputies are not built yet: there is no command for them, and the package offers none, until the service
   applies one.
4. **Ship the definition.** The pipeline posts the JSON document to `POST /v1/definitions` and publishes
   it (`POST /v1/definitions/{id}/publish`). An unchanged document creates no version.
5. **Start a case** in the same save as the system's own record:

   ```csharp
   var commandId = workflow.StartCase("buying.order", order.Number, variablesJson, actingUserId: user.Id);
   await db.SaveChangesAsync(ct);   // the order and the command leave together
   ```

   `businessKey` is the system's own identifier of the record: a second start with the same key while the first
   case is open starts nothing. `commandId` is the identity of the command: the service keeps a receipt for it
   (per client system) in the same transaction as what the command changed, so the same command sent again, in a
   new envelope and even after the case closed, changes nothing. To retry a command, send it with the same
   `commandId`; a new one is a new command. A command with an empty `CommandId` is refused
   (`Workflow.Client.CommandIdRequired`). Receipts are kept as long as the technical rows
   (`Workflow:Retention`), which is longer than the topic keeps a command.
6. **Show the work.** The screens list `GET /v1/tasks?view=mine` and `view=available`, show each task's offered
   actions, and post `claim`, `complete`, `release`, `delegate`. What is offered is what is accepted.
7. **Do jobs.** One `IWorkflowJobHandler` per job type; the system's consumer on `workflow.jobs.v1` hands each
   `JobCreated` to `WorkflowJobDispatcher.DispatchAsync`, which sends `CompleteJob` or `FailJob` through the
   outbox. A handler is one short transaction; longer work answers `WorkflowJobResult.Deferred()` and sends the
   result later with `IWorkflowCommands.CompleteJob`, echoing `CommandKey`, `JobId` and `Attempt`. A worker that
   prefers HTTP uses `/v1/jobs/activate`, `complete`, `fail`, `extend` instead.

   **`JobId` is the key of the work.** When an answer does not reach the service before the job's time runs
   out, the service offers the job again: a new `JobCreated` event, a higher `Attempt`, the same `JobId`. The
   consumer's inbox stops the same *event* twice, not the same *job*. So the system registers an
   `IWorkflowJobLedger` over a table of its own (job id as primary key, the outcome), written in the transaction
   of the consumer: the dispatcher asks it first, answers again what was answered, and does not call the handler
   for a job that is finished. The dispatcher cannot be built without one. A handler that fails with retry, or
   defers, is asked again and looks the job up by `JobId` itself. The reference is
   `A_job_this_system_finished_is_not_done_again_when_the_service_offers_it_again` in the package's tests.
8. **React to events.** The consumer on `workflow.cases.v1` reads with `WorkflowEventReader` and updates the
   system's record, for example from `CaseCompleted.Outcome`:

   ```csharp
   if (WorkflowEventReader.TryRead<CaseStarted>(eventType, payload, out var started)
       && CaseSeqGuard.Follows(order.WorkflowCaseId, order.WorkflowStartedAt, started.CaseId, started.OccurredAtUtc))
   {
       // The record follows this case from now on: its business key may be used again after a case closed.
       order.WorkflowCaseId = started.CaseId;
       order.WorkflowStartedAt = started.OccurredAtUtc;
       order.WorkflowMark = started.CaseSeq;
   }
   else if (WorkflowEventReader.TryRead<CaseCompleted>(eventType, payload, out var completed)
       && order.WorkflowCaseId is { } followed
       && CaseSeqGuard.Check(followed, order.WorkflowMark, completed.CaseId, completed.CaseSeq) != CaseSeqVerdict.Drop)
   {
       order.Close(completed.Outcome);
       order.WorkflowMark = completed.CaseSeq;
   }
   ```

   `CaseSeq` counts the events of one case on one topic, from 1 and without a gap: the three topics count
   separately, so a reader of `workflow.cases.v1` sees no gap because a task or a job event happened in between.
   The mark belongs to a case, not to a business key: the record keeps the id of the case it follows, the time
   that case started and one mark for each topic it reads. An event of any other case is dropped, so the result
   of an older case never overwrites a newer one, and a new case is never discarded for its low numbers.

   `CommandRejected` carries the `CommandId` of a command the service refused, with the codes of the reasons.
9. **Operate.** The system's owner watches the incidents of its definitions (`GET /v1/incidents`), and plans
   versions and the move of running cases (`POST /v1/migrations`) with the process owner.

## Rules that keep it correct

- Delivery is at least once in both directions. Commands are idempotent by `CommandId` (a stored receipt per
  client system, not only the envelope's `message-id`); a refused command leaves no receipt and is judged again
  when it is sent again; a message is idempotent by its `MessageId`. Events are dropped by
  `message-id` (the platform inbox) or by `CaseSeq`, which is kept per case and topic.
- The Kafka key of every command of one case is `WorkflowKeys.Case(definitionKey, businessKey)`: the commands of
  one case keep their order. Events echo it as `CommandKey`.
- A reader skips an `event-type` it does not know: a newer service may send more.
- Variables and payloads are JSON objects; the definition declares what it reads.
