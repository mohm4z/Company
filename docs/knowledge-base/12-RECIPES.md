# 12. Recipes: step-by-step for common work

Ordered checklists that tie the layer files together (A–K for work inside this repository, L for a feature that uses
the Workflow engine). Follow them in order; each step names the file that holds the
rules for it. Paths use `<Svc>` (PascalCase service), `<svc>` (lower case), `<Aggregate>` / `<Aggregates>`.

---

## Recipe A. A new business feature (CRUD) in an existing service

Reference: Sales → Customers.

**Domain** ([02 §4](02-BACKEND.md#4-domain-layer))
1. `<Svc>.Domain/<Aggregates>/<Aggregate>.cs`: sealed aggregate, private constructor, `static Result<T> Create(...)`,
   intention methods returning `Result`, `IVersioned` if edited in a form, private EF constructor.
2. `<Aggregate>Id.cs` (`readonly record struct` over `Guid` with `New()`), `<Aggregate>Errors.cs` (codes, fields, max
   lengths), `I<Aggregate>Repository.cs`.
3. Domain tests for every rule and error.

**Application** ([02 §5](02-BACKEND.md#5-application-layer))
4. `Features/<Aggregates>/Commands/{Create,Update,Delete}<Aggregate>/` with command + handler.
5. `Features/<Aggregates>/Queries/{List<Aggregates>,Get<Aggregate>ById}/` + `I<Aggregate>ReadStore.cs`.
6. `<Aggregate>Dto.cs`, `<Aggregate>Mapping.cs` (`ToDto()`), `<Aggregate>Cache.cs` (tags) and `<Aggregate>Realtime.cs`
   (topic) if used.
7. Permission constants in `Permissions/<Svc>Permissions.cs` (`<Svc>.<Aggregates>.View` / `.Manage`).
8. Register the handlers in `DependencyInjection.cs`.
9. Application tests for each handler path.

**Infrastructure** ([03](03-DATA-AND-PERSISTENCE.md))
10. `Persistence/Configurations/<Aggregate>Configuration.cs` (UPPER_SNAKE names, keys, indexes, `ROW_VERSION`,
    `IsAuditable`).
11. `DbSet` in the `DbContext`; `Repositories/<Aggregate>Repository.cs`; `ReadModels/<Aggregate>ReadStore.cs`
    (`AsNoTracking`, projection, keyset paging if unbounded); `Caching/Cached<Aggregate>ReadStore.cs` if cached.
12. Register them in `DependencyInjection.cs`.
13. `dotnet ef migrations add Add<Aggregates> ...`; integration tests for the read store.

**Api** ([02 §7](02-BACKEND.md#7-api-layer))
14. `Requests/<Aggregate>Request.cs` with `[Description]`s and `Version` for updates.
15. `Endpoints/<Aggregates>/<Aggregate>Endpoints.cs`: group, names, descriptions, `Produces*`, `.WithIdempotency()` on
    create (decide `required` / `atomic`; never on a response that carries a one-time secret: Constitution 7.3),
    `.RequirePermission(...)` last, never `.AllowAnonymous()` (Constitution 6.1).
16. Manifest entries in `Permissions/<Svc>PermissionManifest.cs` (English + Arabic); `app.Map<Aggregate>Endpoints()` in
    `Program.cs` before `VerifyEveryEndpointRequiresAPermission()`.
17. Realtime topic declared in `Infrastructure/Realtime/<Svc>RealtimeTopics.cs` if screens should refresh themselves.

**Frontend** ([06](06-FRONTEND.md))
18. Run the service + Web.Bff; `npm run generate:api -- --project <svc>` (only that client; [06 §5](06-FRONTEND.md#5-calling-the-backend)).
19. `npm run generate:feature -- <module> <aggregates> page`.
20. `permissions.ts`, route `handle.permission`, `nav.ts`, query keys, realtime topic constant.
21. `api/use<Aggregates>Query.ts`, `api/use<Aggregate>Mutations.ts` (idempotency key on create, version on update).
22. `schema.ts` (same rules as the aggregate), `components/<Aggregate>FormDialog.tsx`, `components/<Aggregates>Table.tsx`,
    the page with loading/empty/error states, field error mapping, delete confirmation, History link to the audit trail.
23. Texts in `locales/ar/<module>.json` and `locales/en/<module>.json`.
24. `<aggregates>.test.tsx` covering [06 §13](06-FRONTEND.md#13-tests).

**Finish** ([11 §6](11-WORKFLOW-AND-DEFINITION-OF-DONE.md#6-definition-of-done))
25. All gates green; open the screen and use it against the real services; update the root README features table.

## Recipe B. A new business service

Reference: Inventory (simple) and Sales (with worker, gRPC, Integration).

1. **Decide** the bounded context: write `docs/CONTEXT-MAP.md` and `docs/UBIQUITOUS-LANGUAGE.md` for it; confirm no
   existing service owns the capability ([01 §2](01-ARCHITECTURE.md#2-kinds-of-projects)).
2. **Skeleton**: create `backend/Services/<Svc>/` exactly as [02 §1](02-BACKEND.md#1-service-skeleton) (copy the
   Inventory tree and rename; keep the `.gitkeep` folders), add the projects to `Company.sln` and a `<Svc>.slnf`.
3. **Project references** per layer (Domain → `BB.Domain`; Application → Domain, Contracts, `BB.Application`;
   Infrastructure → Application, `BB.Infrastructure`, `BB.Messaging`, `BB.Caching`, `Platform.Audit.Client`,
   `Platform.Notification.Client` (and `BB.Jobs` / `Platform.Integration.Client` when used); Api →
   Application, Infrastructure, `BB.Web`, `BB.Security`, `BB.Observability`, `Platform.Authorization.Client`,
   `Platform.Notification.Client`). Package versions only in `Directory.Packages.props`.
4. **Architecture tests**: `<Svc>.ArchitectureTests/LayerDependencyTests.cs` (copy Sales', change the names). Add the
   new service's prefix to the `OtherServices` list of the other services' tests.
5. **Database**: new Oracle user/schema `<SVC>`, connection string `<Svc>Db` (empty in `appsettings.json`, local value
   in `appsettings.Development.json`), `<Svc>DbContext` with the BB configurations it needs, first migration.
6. **Host**: `Program.cs` in the order of [02 §7](02-BACKEND.md#programcs-order); `AddPlatformObservability("<svc>")`;
   `<Svc>PermissionManifest`; `/health`, readiness, `--migrate`; `launchSettings.json` with the next free port.
7. **Kafka**: `Kafka:ClientId = <svc>-api`, `ConsumerGroupId = <svc>-service`; a `KafkaUser` named `<svc>-api` with
   topic ACLs for the manifest topics it writes (`authz.permission-manifests.v1`, `notification.realtime-topics.v1`),
   the effective permissions it reads, `audit.entries.v1` and its own topics, **and two group ACLs**: the prefix
   `<svc>-api-` and the literal `<svc>-service` (the inbox group is not covered by the prefix; copy `sales-api` in
   `kafka-users.yaml`, [05 §2](05-MESSAGING-AND-INTEGRATION.md#2-kafka-topics)). `KafkaDeployRulesTests` fails without
   them.
8. **Identity**: a machine client if it calls gRPC; `Authentication` section (audience `company-api`, `ServiceAudience`
   if it serves gRPC).
9. **Gateway**: route + cluster + openapi/swagger routes in `Web.Bff/appsettings.json`, the Swagger entry in
   `Web.Bff/Program.cs`, the destination override in `backend/BFF/deploy/helm/values.yaml`.
10. **Deploy**: `deploy/Dockerfile`, `deploy/helm/values.yaml`, CI `images` matrix, `.claude/launch.json`.
11. **Frontend**: add the service to `orval.config.ts`; `npm run generate:module -- <module>`.
12. **Docs**: root README (features, services, ports, topics, repository layout), `backend/README.md` section,
    `HOW-TO-RUN.md` settings, chart README table, [01-ARCHITECTURE.md §3](01-ARCHITECTURE.md#3-services-ports-and-ownership).
13. Build its first feature with Recipe A.

## Recipe C. Sharing data between two services

1. Prefer an event from the owner and a copy in the reader ([05 §1](05-MESSAGING-AND-INTEGRATION.md#1-choosing-the-transport)).
2. Owner: event records + topic + samples, `outbox.Enqueue` in every command that changes the data, a `republish`
   operator endpoint.
3. Reader: a local aggregate for the copy (`FromInventory(...)`, `ApplyChange(...)`, `MarkRemoved(...)`, ignores older
   events), its table and migration, consumer + Application handler, cache invalidation after save, realtime change.
4. Topics, `.dlq`, ACLs as code; contract samples; tests.
5. Only if the reader truly must wait for a fresh answer: gRPC (Recipe D).

## Recipe D. A synchronous gRPC call between services

1. Write down why the caller cannot continue without the answer and why a copy is not enough.
2. Server: `.proto` in `<Svc>.Contracts/Protos/<svc>/internal/v1/`, read methods `NO_SIDE_EFFECTS`; add the module to
   `backend/buf.yaml`; `AddPlatformGrpcServer()`, service class in `Api/GrpcServices/`,
   `MapPlatformGrpcService<T>().RequireServiceCaller("<svc>.internal")`; Helm `grpc.enabled: true`; `EXPOSE 8080 8081` in the Dockerfile ([09 §1](09-DEPLOYMENT-AND-CONFIG.md#1-images)).
3. Identity: the scope and the caller's machine client (`Identity:ServiceScopes`, `Identity:MachineClients`).
4. Caller: `AddPlatformGrpcClient<T>("<svc>", audience: "<svc>", scope: "<svc>.internal")`, address and timeout in
   configuration, an anti-corruption adapter mapping failures to `Error.Unavailable(..., errorId)`.
5. Tests on both sides; the multipod spread check before production (`backend/README.md`).

## Recipe E. Calling a third party

1. Never from the business service. Define (or reuse) an Integration **capability** and operation in
   `Integration.Contracts`; implement it in a connector (`Integration.Connectors.<Vendor>`).
2. In the business service: a port in `Application/Abstractions` (`I<Thing>Verifier`), its adapter in
   `Infrastructure/AntiCorruptionLayer/Integration/`, a no-op default, an options switch (`Required | Off`).
3. Sync when the user must wait; async (`EnqueueAsync` + result handler) otherwise; inbound handler for partner events.
4. Allow the caller in `Integration:Callers`; follow [docs/plans/INTEGRATION-PLAN.md](../plans/INTEGRATION-PLAN.md).

## Recipe F. A new permission

[04 §3](04-SECURITY-AND-PERMISSIONS.md#3-permissions) and [04 §7](04-SECURITY-AND-PERMISSIONS.md#7-checklist-a-new-protected-endpoint).

## Recipe G. A new event

[05 §9](05-MESSAGING-AND-INTEGRATION.md#9-checklist-a-new-event).

## Recipe H. A new background job

**A job in a service that already has a worker:** [08 §6](08-BACKGROUND-JOBS.md#6-checklist-a-new-job) only. The jobs
screen already lists the service.

**A service's first job (onboarding a new worker):** 08 §6, plus:

1. The worker host `<Svc>.Worker` (copy `Sales.Worker`: `<Svc>WorkerHost`, `Program.cs` with `--migrate`),
   `Add<Svc>Persistence` split from the API-only registrations, `ApplyJobHistory()` and `JobLockConfiguration` in the
   `DbContext`.
2. `<Svc>.Jobs.View` / `<Svc>.Jobs.Manage` in the API host's permission manifest (English and Arabic).
3. `Dockerfile.worker`, `values.worker.yaml`, a `<svc>-worker` Kafka user, the CI image, the next dev port in
   `launchSettings.json`.
4. Web.Bff: routes `jobs-<svc>*`, cluster `<svc>-worker` (appsettings and Helm values), **and** the `Jobs:Workers`
   entry with `Service`, `Cluster`, `ViewPermission`, `ManagePermission`, `Name`, `NameAr`
   ([08 §4](08-BACKGROUND-JOBS.md#4-management-api-and-screen)). Without that entry the worker's API works, but the
   jobs screen never shows the service.
5. Verify: a `JobsRoutesTests` case, and `GET /api/jobs/overview` as a user with `<Svc>.Jobs.View` lists `<svc>` with
   status `ok`.

## Recipe I. A new screen on an existing API

[06 §14](06-FRONTEND.md#14-checklist-for-a-new-screen).

## Recipe J. A new setting

[09 §4](09-DEPLOYMENT-AND-CONFIG.md#4-configuration) rule 6.

## Recipe K. A new metric, alert or dashboard panel

[07 §5](07-OBSERVABILITY.md#5-metrics).

## Recipe L. Using the Workflow engine from a service

For a feature that **starts a workflow case, lets people work its human tasks, or handles a workflow job or event**.
This is integrating with the engine; changing the engine itself is contributing to `backend/Platform/Workflow` and
follows [WORKFLOW-PLAN.md](../plans/WORKFLOW-PLAN.md).

Sources, in this order:

- [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](../../backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md):
  the steps and the correctness rules (this recipe applies them to our layers).
- [`docs/api/openapi.json`](../../backend/Platform/Workflow/docs/api/openapi.json) (HTTP, held true by
  `OpenApiFileTests`) and [`docs/api/asyncapi.json`](../../backend/Platform/Workflow/docs/api/asyncapi.json) (the five
  topics and every message, held true by `AsyncApiFileTests`).
- [WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md): before you rely on a capability, check its row. ⚠️ means built but not
  proven, ❌ means planned; say in the PR which ones your feature depends on.

Steps:

1. **References by layer.** Application → `Workflow.Contracts` (records, `WorkflowTopics`, `WorkflowKeys`, the
   `WorkflowCommands` factories). Infrastructure and Api → `Platform.Workflow.Client` (`IWorkflowCommands`,
   `WorkflowEventReader`, `CaseSeqGuard`, `IWorkflowJobHandler`, `WorkflowJobDispatcher`, `AddWorkflowClient`). Nothing
   else of the Workflow service (Constitution 2.3).
2. **Registration.** The platform administrator adds `Workflow:Clients:<code>` (the `owner` of your definitions); the
   host calls `services.AddWorkflowClient("<code>")`. The service's `KafkaUser` gets `Write` on `workflow.commands.v1`,
   `Read` on each event topic it consumes, and its consumer group (05 §2).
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
