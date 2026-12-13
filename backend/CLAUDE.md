# Backend — the rules of this folder

Loaded only when work enters `backend/`. This is the short form of the area files of
[`../.factory/rules-details/code/`](../.factory/rules-details/code/README.md): read the area file of your task for the full rule. Where this file and an area file differ, the area file
wins and this file is corrected in the same change. The rules of every folder are `../CLAUDE.md` and
`../.claude/rules/code-rules.md`.

Stack: .NET 10, minimal APIs, EF Core on Oracle (one schema per service), Kafka with outbox/inbox, gRPC through
`BB.Grpc`, Redis cache and backplane, Hangfire workers, xUnit. No controllers, MediatR, AutoMapper or FluentValidation.

## Start from a reference (rule 1.1)
- Business feature: Sales → Customers (`Services/Sales`, endpoints in `Sales.Api/Endpoints/Customers/CustomerEndpoints.cs`).
  Simpler aggregate: Inventory → Warehouses. Steps: [Recipe A](../.factory/rules-details/code/recipes/a-business-feature.md); new service: [Recipe B](../.factory/rules-details/code/recipes/b-business-service.md).
- Events, gRPC, third parties, jobs: the rows of rule 1.1 and Recipes C–H.
- Workflow integration (start a case, human tasks, workflow jobs or events):
  [Recipe L](../.factory/rules-details/code/recipes/l-workflow-engine.md) and
  [`Platform/Workflow/docs/INTEGRATION-GUIDE.md`](Platform/Workflow/docs/INTEGRATION-GUIDE.md).
- No new pattern, library, project kind or folder kind without the lead's decision (rule 1.2; `../CLAUDE.md` «No enhancement without the lead's approval»).

## Layers and folders (Article 4, backend.md «Service skeleton»)
- Projects: `<Svc>.Domain`, `.Contracts`, `.Application`, `.Infrastructure`, `.Api`, `.Worker` (only with jobs);
  platform services also `Platform.<Svc>.Client`. Folder kinds inside each project: backend.md «Service skeleton» "Inside each project";
  recorded platform differences: [architecture.md «Which template applies where»](../.factory/rules-details/code/architecture.md#21-which-template-applies-where).
- Domain → `BB.Domain` only. Application has no EF, ASP.NET, Kafka, Redis, `BB.Web`, `BB.Messaging`. `DbContext`,
  migrations and consumers live in Infrastructure. `BB.*` building blocks are technical only.
- Business rules live in the aggregate; handlers orchestrate; an endpoint only binds, calls the handler and maps the
  `Result` (`result.IsSuccess ? TypedResults.Ok(...) : result.ToProblem()`). A business `if` in an endpoint is a defect.

## Boundaries (Articles 2, 3)
- A service that keeps data owns one Oracle schema and never reads or writes another's.
- Other services only through their `*.Contracts` or a `Platform.*.Client`; Kafka through the outbox is the default,
  gRPC through `BB.Grpc` only when the caller cannot go on without the answer. Third parties only through the
  Integration service. The browser reaches REST APIs only through `BFF/Web.Bff`.

## Hard rules
- Errors are values: `Result` / `Result<T>` with `Error`s made from the owner's error catalog, never thrown for a
  business outcome. Codes are `<CAT>-<SVC>-<NNNN>`, allocated by `backend/Tools/ErrorCatalog`, never typed. The kind
  decides the HTTP status; a dependency that is down answers `503`, never `502` or `504`. Failures leave only through
  `ToProblem()` as RFC 9457 Problem Details; no host sets up its own problem details or exception handler
  ([errors.md](../.factory/rules-details/code/errors.md), Article 5).
- Every user-facing endpoint: user token + `.RequirePermission(...)`, last in the chain. Other policies only for the
  callers of rule 6.1. Permissions are `<Service>.<Resource>.<Action>` with English and Arabic names.
- Creates: `.WithIdempotency()`; decide `required` and `atomic: true` (rule 7.3). The one exception is an
  endpoint that returns a one-time secret (`CreatePartnerKey`).
- Updates: `IVersioned`, `Concurrency.Check(...)` first, stale edit → `409` (Integration's management API: `If-Match` →
  `412` / `428`, rule 7.2). One use case = one `SaveChangesAsync`.
- `outbox.Enqueue(...)` and `IRealtimeNotifier.Changed(...)` before `SaveChangesAsync`; cache invalidation after it.
  A consumer that changes data derives from `KafkaInboxConsumer<TDbContext>` (rule 3.5).
- Logs: `ILogger<T>` with message templates (`CA2254` is an error); no bodies, headers, tokens, secrets or personal
  data (observability.md «Writing logs»). Time from `TimeProvider` (`IClock` is G22), never `DateTime.Now` / `UtcNow` in Domain or Application.
- Migrations: `dotnet ef migrations add` in the owning service's Infrastructure, in the same commit as the model change;
  never edit a merged migration; safe for a rolling upgrade; outside Development they run only through `--migrate`
  ([data-persistence.md «Migrations»](../.factory/rules-details/code/data-persistence.md#5-migrations)).
- Jobs only in `<Svc>.Worker` with `BB.Jobs`; no `BackgroundService` timers for business work ([background-jobs.md](../.factory/rules-details/code/background-jobs.md)).

## Tests and done (Article 11, testing.md)
- Every feature ships with domain and application tests; a bug fix starts with a failing test. Architecture rules are
  in each service's `ArchitectureTests` and in `Tests/Solution.ArchitectureTests`; never weaken one to pass.
- Done = Project values: Check commands pass (from `backend/`: `dotnet build Company.sln` and
  `dotnet test Company.sln`; while working: `dotnet test <Svc>.slnf`), docs updated, real result reported. When a running local stack locks `bin/`, build with
  `--artifacts-path <folder>` and set `COMPANY_BACKEND_ROOT` to this folder so the source-scanning rules find it.
