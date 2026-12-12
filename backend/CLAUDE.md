# Backend — rules for AI agents

Read first: [`../docs/knowledge-base/00-CONSTITUTION.md`](../docs/knowledge-base/00-CONSTITUTION.md) (binding; it wins
over this file and every other document), then [`02-BACKEND.md`](../docs/knowledge-base/02-BACKEND.md) and the layer
files of your task from the [index](../docs/knowledge-base/README.md): 01 architecture, 03 data, 04 security, 05
messaging, 07 observability, 08 jobs, 09 deployment, 10 testing, 12 recipes. This file is a short summary; when it and
the knowledge base disagree, the knowledge base is right.

Stack: .NET 10, minimal APIs, EF Core on Oracle (one schema per service), Kafka with outbox/inbox, gRPC through
`BB.Grpc`, Redis cache and backplane, Hangfire workers, xUnit. No controllers, MediatR, AutoMapper or FluentValidation.

## Start from a reference (Constitution 1.1)
- Business feature: Sales → Customers (`Services/Sales`, endpoints in `Sales.Api/Endpoints/Customers/CustomerEndpoints.cs`).
  Simpler aggregate: Inventory → Warehouses. Steps: [Recipe A](../docs/knowledge-base/12-RECIPES.md#recipe-a-a-new-business-feature-crud-in-an-existing-service); new service: [Recipe B](../docs/knowledge-base/12-RECIPES.md#recipe-b-a-new-business-service).
- Events, gRPC, third parties, jobs: the rows of Constitution 1.1 and Recipes C–H.
- Workflow integration (start a case, human tasks, workflow jobs or events):
  [Recipe L](../docs/knowledge-base/12-RECIPES.md#recipe-l-using-the-workflow-engine-from-a-service) and
  [`Platform/Workflow/docs/INTEGRATION-GUIDE.md`](Platform/Workflow/docs/INTEGRATION-GUIDE.md).
- No new pattern, library, project kind or folder kind without a written decision (Constitution 1.2, Article 12).

## Layers and folders (Constitution 4, 02 §1)
- Projects: `<Svc>.Domain`, `.Contracts`, `.Application`, `.Infrastructure`, `.Api`, `.Worker` (only with jobs);
  platform services also `Platform.<Svc>.Client`. Folder kinds inside each project: 02 §1 "Inside each project";
  recorded platform differences: [01 §2.1](../docs/knowledge-base/01-ARCHITECTURE.md#21-which-template-applies-where).
- Domain → `BB.Domain` only. Application has no EF, ASP.NET, Kafka, Redis, `BB.Web`, `BB.Messaging`. `DbContext`,
  migrations and consumers live in Infrastructure. `BB.*` building blocks are technical only.
- Business rules live in the aggregate; handlers orchestrate; an endpoint only binds, calls the handler and maps the
  `Result` (`result.IsSuccess ? TypedResults.Ok(...) : result.ToProblem()`). A business `if` in an endpoint is a defect.

## Boundaries (Constitution 2, 3)
- A service that keeps data owns one Oracle schema and never reads or writes another's.
- Other services only through their `*.Contracts` or a `Platform.*.Client`; Kafka through the outbox is the default,
  gRPC through `BB.Grpc` only when the caller cannot go on without the answer. Third parties only through the
  Integration service. The browser reaches REST APIs only through `BFF/Web.Bff`.

## Hard rules
- Errors are values: `Result` / `Result<T>` with typed `Error`s from `<Aggregate>Errors`, codes
  `<Aggregate>.<Field>.<Reason>`, never thrown for a business outcome; failures leave only through `ToProblem()` as
  RFC 7807 Problem Details; no host sets up its own problem details or exception handler (Constitution Article 5).
- Every user-facing endpoint: user token + `.RequirePermission(...)`, last in the chain. Other policies only for the
  callers of Constitution 6.1. Permissions are `<Service>.<Resource>.<Action>` with English and Arabic names.
- Creates: `.WithIdempotency()`; decide `required` and `atomic: true` (Constitution 7.3). The one exception is an
  endpoint that returns a one-time secret (`CreatePartnerKey`).
- Updates: `IVersioned`, `Concurrency.Check(...)` first, stale edit → `409` (Integration's management API: `If-Match` →
  `412` / `428`, Constitution 7.2). One use case = one `SaveChangesAsync`.
- `outbox.Enqueue(...)` and `IRealtimeNotifier.Changed(...)` before `SaveChangesAsync`; cache invalidation after it.
  A consumer that changes data derives from `KafkaInboxConsumer<TDbContext>` (Constitution 3.5).
- Logs: `ILogger<T>` with message templates (`CA2254` is an error); no bodies, headers, tokens, secrets or personal
  data (07 §2). Time from `IClock` / `TimeProvider`, never `DateTime.Now` / `UtcNow` in Domain or Application.
- Migrations: `dotnet ef migrations add` in the owning service's Infrastructure, in the same commit as the model change;
  never edit a merged migration; safe for a rolling upgrade; outside Development they run only through `--migrate`
  ([03 §5](../docs/knowledge-base/03-DATA-AND-PERSISTENCE.md#5-migrations)).
- Jobs only in `<Svc>.Worker` with `BB.Jobs`; no `BackgroundService` timers for business work (08).

## Tests and done (Constitution 11, 10)
- Every feature ships with domain and application tests; a bug fix starts with a failing test. Architecture rules are
  in each service's `ArchitectureTests` and in `Tests/Solution.ArchitectureTests`; never weaken one to pass.
- Done = from `backend/`: `dotnet build Company.sln` and `dotnet test Company.sln` pass (while working:
  `dotnet test <Svc>.slnf`), docs updated, real result reported. When a running local stack locks `bin/`, build with
  `--artifacts-path <folder>` and set `COMPANY_BACKEND_ROOT` to this folder so the source-scanning rules find it.
