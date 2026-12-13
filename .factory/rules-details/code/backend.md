# Backend (.NET services)

How backend code is written, layer by layer. The reference is **Sales → Customers**; every rule below can be seen in
`backend/Services/Sales/src`. Binding rules: Article 4 below, Article 5 in
[errors.md](errors.md), Article 6 in [security-permissions.md](security-permissions.md) and Article 7 in
[data-persistence.md](data-persistence.md).

---

## Article 4. Layers inside a service

4.1 Every service that has business data has the same principal layers and the same dependency direction (a service
with no data, such as Notification, has only its `Api`, `Contracts` and client projects). This is a baseline, not the
full project list: a platform service may add recorded projects around it, such as Integration's gateway host and
connectors ([backend.md «Service skeleton»](#1-service-skeleton), [architecture.md «Which template applies where»](architecture.md#21-which-template-applies-where)):

```
Api ─► Application ─► Domain ─► BB.Domain
 │          │
 └─► Infrastructure ─► Application
Contracts ─► (nothing of ours)
```

| Layer | Holds | MUST NOT hold |
|---|---|---|
| `Domain` | Aggregates, value objects, strongly typed ids, `XxxErrors`, repository interfaces, domain rules | EF, HTTP, Kafka, logging, configuration |
| `Contracts` | Topic names, integration event records, `.proto` files, samples | Anything that references our code |
| `Application` | One folder per command/query with its handler, DTOs, ports (`IUnitOfWork`, read stores, outside systems), permission constants, integration-event handlers | EF Core, `DbContext`, ASP.NET, Kafka, Redis, `BB.Web`, `BB.Messaging` |
| `Infrastructure` | `DbContext`, EF configurations, repositories, read stores, caching decorators, migrations, Kafka consumers, anti-corruption adapters | HTTP endpoints, `BB.Web` |
| `Api` | `Program.cs`, minimal-API endpoints, request records, the permission manifest, gRPC services | Business rules, data access |

*Enforced by:* `LayerDependencyTests` in each service's `ArchitectureTests` (handlers only in Application, `DbContext`
only in Infrastructure, Domain types expose no EF/HTTP types).

4.2 Business rules live in the **aggregate**. Handlers orchestrate; endpoints only bind, call the handler and map the
result. An endpoint with an `if` about business data is a defect.

---
## 1. Service skeleton

Sales is the base template. A **business service** has exactly this shape. A **platform service that owns data**
starts from it and keeps its five principal layers (`Domain`, `Contracts`, `Application`, `Infrastructure`, `Api`) and
their dependency direction (rule 4.1), but its full list of projects may carry recorded extensions:

- **Integration** adds `Integration.Gateway` (the partner-facing host on its own address),
  `Integration.Connectors.Abstractions` (the connector SDK) and one `Integration.Connectors.<Vendor>` project per third
  party (today `Integration.Connectors.MockPartner`). The authoritative references are `backend/Platform/Integration/src/`,
  `Solution.ArchitectureTests/IntegrationRulesTests.cs` (connectors reference only the SDK and the contracts, only the
  Integration hosts reference connectors) and [INTEGRATION-PLAN.md](../../../docs/plans/INTEGRATION-PLAN.md) section 4 and section 6.
- A platform service with no data of its own (**Notification**) has only `<Svc>.Api`, `<Svc>.Contracts` and
  `Platform.<Svc>.Client`.
- The other recorded platform differences (**Audit**, **Workflow**) are in
  [architecture.md «Which template applies where»](architecture.md#21-which-template-applies-where).

Create empty folders with a `.gitkeep`; do not invent other top-level folders. A project kind that none of these has is
the lead's decision (`CLAUDE.md` «No enhancement without the lead's approval»), not a copy of an extension.

```
backend/Services/<Svc>/                      (or backend/Platform/<Svc>/)
├── deploy/
│   ├── Dockerfile                           API image
│   ├── Dockerfile.worker                    only if the service has a <Svc>.Worker
│   └── helm/values.yaml (+ values.worker.yaml)
├── docs/
│   ├── CONTEXT-MAP.md                       upstream/downstream contexts, ACLs, published language
│   └── UBIQUITOUS-LANGUAGE.md               the terms of this bounded context
├── src/
│   ├── <Svc>.Domain/
│   ├── <Svc>.Contracts/
│   ├── <Svc>.Application/
│   ├── <Svc>.Infrastructure/
│   ├── <Svc>.Api/
│   ├── <Svc>.Worker/                        only with background jobs (background-jobs.md)
│   └── Platform.<Svc>.Client/               platform services only: what callers reference
│   (Integration also: Integration.Gateway/, Integration.Connectors.Abstractions/, Integration.Connectors.<Vendor>/)
└── tests/
    ├── <Svc>.Domain.Tests/
    ├── <Svc>.Application.Tests/
    ├── <Svc>.IntegrationTests/
    ├── <Svc>.ArchitectureTests/             LayerDependencyTests (copy Sales')
    └── <Svc>.Worker.Tests/                  only with a worker
```

Plus: `backend/<Svc>.slnf` (solution filter) and the projects in `Company.sln`. The full reference tree is in
[`SCAFFOLD-REVIEW.md`](../../../SCAFFOLD-REVIEW.md): check every new folder against it.

### Inside each project

```
<Svc>.Domain/
  <Aggregate>/                 <Aggregate>.cs, <Aggregate>Id.cs, <Aggregate>Errors.cs, I<Aggregate>Repository.cs
  Errors/                      error-catalog.json + the generated <Svc>ErrorCodes.g.cs (rule 5.3, 5.4)
    Enums/ Events/ Factories/ Policies/ Rules/ Specifications/ ValueObjects/   (only when used)
  Shared/ValueObjects/         value objects used by several aggregates (Email, Money)
  Services/                    domain services (PricingService)
  Ports/                       ports the domain needs (IExchangeRateProvider)

<Svc>.Contracts/
  Topics.cs                    Kafka topic names (const string)
  IntegrationEvents/           event records
  Samples/<topic>/<Event>.json baseline samples (messaging-integration.md)
  Protos/<svc>/internal/v1/    gRPC contracts (only if the service serves gRPC)

<Svc>.Application/
  Abstractions/                IUnitOfWork, ports to the outside (ITaxNumberVerifier); time is TimeProvider (G22)
  Features/<Aggregates>/
    Commands/<Verb><Aggregate>/   <Verb><Aggregate>Command.cs, ...CommandHandler.cs, [...CommandValidator.cs]
    Queries/<Name>/               <Name>Query.cs, <Name>QueryHandler.cs
    Queries/I<Aggregate>ReadStore.cs
    <Aggregate>Dto.cs  <Aggregate>Mapping.cs  <Aggregate>Cache.cs  <Aggregate>Realtime.cs  <Rule>Rule.cs
  IntegrationEventHandlers/<ProducerSvc>/   handlers for events of other services
  Permissions/<Svc>Permissions.cs
  ProcessManagers/
  DependencyInjection.cs       Add<Svc>Application()

<Svc>.Infrastructure/
  Persistence/                 <Svc>DbContext.cs, UnitOfWork.cs, MigrationExtensions.cs,
                               Configurations/, Repositories/, ReadModels/, Migrations/
  Caching/                     Cached<X>ReadStore decorators
  Messaging/Consumers/         Kafka consumers
  AntiCorruptionLayer/<Other>/ adapters to Integration, MasterData, ...
  Jobs/<Svc>Jobs.cs            job definitions
  Realtime/<Svc>RealtimeTopics.cs
  Time/SystemClock.cs
  DependencyInjection.cs       Add<Svc>Infrastructure(), Add<Svc>Persistence(), ...

<Svc>.Api/
  Program.cs
  Endpoints/<Aggregates>/<Aggregate>Endpoints.cs
  Requests/<Aggregate>Request.cs
  Permissions/<Svc>PermissionManifest.cs
  GrpcServices/                only if the service serves gRPC
```

## 2. Naming

| Thing | Pattern | Example |
|---|---|---|
| Project | `<Svc>.<Layer>` | `Sales.Application` |
| Namespace | matches the folder exactly | `Sales.Application.Features.Customers.Commands.CreateCustomer` |
| Aggregate | singular noun | `Customer` |
| Id | `<Aggregate>Id` (`readonly record struct` over `Guid`) | `CustomerId` |
| Errors | `<Aggregate>Errors` (static class) | `CustomerErrors.EmailTaken` |
| Error code | `<CAT>-<SVC>-<NNNN>`, allocated by `backend/Tools/ErrorCatalog`, never typed (rule 5.2) | `BUS-SAL-0001` |
| Error code name | `<Aggregate>.[<Field>.]<Reason>`, PascalCase, unique within the owner | `Customer.Email.Taken`, `Customer.NotFound` |
| Command / query | `<Verb><Aggregate>Command`, `<Name>Query` | `CreateCustomerCommand`, `ListCustomersQuery` |
| Handler | `<Command>Handler`, `<Query>Handler` | `CreateCustomerCommandHandler` |
| DTO | `<Aggregate>Dto` | `CustomerDto` |
| Request body | `<Aggregate>Request` | `CustomerRequest` |
| Endpoints class | `<Aggregate>Endpoints` with `Map<Aggregate>Endpoints()` | `CustomerEndpoints.MapCustomerEndpoints` |
| Endpoint name (`WithName`) = OpenAPI operationId | `<Verb><Aggregate>` | `CreateCustomer`, `ListCustomers` |
| Repository | `I<Aggregate>Repository` / `<Aggregate>Repository` | `CustomerRepository` |
| Read store | `I<Aggregate>ReadStore` / `<Aggregate>ReadStore` / `Cached<Aggregate>ReadStore` | |
| EF configuration | `<Aggregate>Configuration` | `CustomerConfiguration` |
| DbContext | `<Svc>DbContext`, `public const string Schema = "<SVC>"` | `SalesDbContext.Schema = "SALES"` |
| Permissions | `<Svc>Permissions` constants, `<Svc>PermissionManifest.Declare` | `SalesPermissions.CustomersManage` |
| Kafka consumer | `<Producer><Things>EventsConsumer` | `InventoryWarehouseEventsConsumer` |
| Integration-event handler | `<Things>EventsHandler` | `WarehouseEventsHandler` |
| DI entry points | `Add<Svc>Application`, `Add<Svc>Infrastructure` | |

Database names: tables and columns UPPER_SNAKE_CASE (`CUSTOMERS`, `DEFAULT_WAREHOUSE_ID`), keys `PK_<TABLE>`, foreign
keys `FK_<TABLE>_<WHAT>`, indexes `IX_<TABLE>_<COLUMNS>`, time columns end in `_AT_UTC`. See
[data-persistence.md](data-persistence.md).

## 3. C# style

The build enforces some of these (`TreatWarningsAsErrors`, nullable, `CA2254`, `backend/.editorconfig`); review
enforces the rest.

- File-scoped namespaces; **one public type per file**, the file named after it.
- Classes are `sealed` unless they are designed for inheritance. Implementation classes in Infrastructure are
  `internal sealed`.
- **Primary constructors** for dependency injection (`public sealed class XHandler(IRepo repo, IUnitOfWork uow)`).
- `record` for commands, queries, DTOs, requests and events; `readonly record struct` for ids.
- Collection expressions (`[.. a, .. b]`), pattern matching (`is { } x`, `is not > 0`), `static` lambdas where possible.
- Every `async` method takes a `CancellationToken cancellationToken` as its last parameter and passes it on.
- `ArgumentNullException.ThrowIfNull` / `ArgumentException.ThrowIfNullOrWhiteSpace` for programmer errors only (never for
  user input, which returns a `Result`).
- No `DateTime.Now` / `DateTime.UtcNow` / `Guid.NewGuid()` scattered in logic: time comes from `TimeProvider` (an
  `IClock` port is G22); new ids from `<Aggregate>Id.New()`.
- Regexes are `[GeneratedRegex]` on a `partial` type.
- Hot-path or repeated log lines use `[LoggerMessage]` source-generated methods; others use `ILogger` with message
  templates. Never string interpolation in a log call.
- **XML doc comments** on every public type and on every member whose reason is not obvious. Explain *why*, and cite
  the design decision (`docs/plans/AUTH-PLAN.md section 7`, `round-2 B-01`), as the existing code does. Do not narrate *what* the
  next line does.
- No commented-out code, no `TODO` without an owner and a reason.

## 4. Domain layer

Reference: `Sales.Domain/Customers/Customer.cs`.

```csharp
public sealed partial class Customer : AggregateRoot<CustomerId>, IVersioned
{
    private Customer(CustomerId id, string name, Email email, ...) : base(id) { ... }

    public string Name { get; private set; }           // state only changes through methods
    public long Version { get; private set; } = 1;     // IVersioned: forms send it back

    public static Result<Customer> Create(string? name, string? email, ..., DateTime nowUtc)
    {
        var validated = Validate(name, email, phone);  // collect ALL field errors, not the first one
        if (validated.IsFailure) return Result.Failure<Customer>([.. validated.Errors]);
        return new Customer(CustomerId.New(), ...);
    }

    public Result Update(..., DateTime nowUtc) { ...; UpdatedAtUtc = nowUtc; Version++; return Result.Success(); }

#pragma warning disable CS8618 // Used by EF Core only.
    private Customer() : base(default) { }
#pragma warning restore CS8618
}
```

Rules:

1. An aggregate is created only through a static factory (`Create`) that returns `Result<T>`; constructors are private.
2. Properties have `private set` (or `private init`). State changes only through intention-revealing methods
   (`Update`, `RevokeTaxNumber`, `LinkCrm`, `MarkRemoved`).
3. Validation of the aggregate's own data happens in the aggregate and returns **every** field error at once (the form
   shows them all).
4. Inputs arrive as nullable primitives (`string?`) and are normalised in the domain (trim, upper/lower case).
5. Limits are `public const int` on the errors class (`CustomerErrors.NameMaxLength`) and reused by the EF
   configuration, so the database and the rule never disagree.
6. Time is a parameter (`DateTime nowUtc`), never read inside the domain.
7. Value objects (`Email`) are `sealed record` with a private constructor, `Create(...)` returning `Result<T>`, and
   `FromStorage(...)` for persistence.
8. Rules that need a repository (uniqueness, "the warehouse exists") are checked by the use case, not the aggregate.
9. Aggregates reference other aggregates **by id** only (`WarehouseId? DefaultWarehouseId`).
10. The domain references only `BB.Domain`. No EF attributes, no JSON attributes, no logging.
11. A change that is not made by the user (a system update from an event) does **not** bump `Version`, so an open form
    can still be saved (see `RevokeTaxNumber`, `LinkCrm`).

`BB.Domain` gives: `Entity`, `AggregateRoot<TId>`, `ValueObject`, `StronglyTypedId`, `Result` / `Result<T>` / `Error`,
`IDomainEvent`, `IBusinessRule`, `Specification`, `Enumeration`, `IVersioned` + `Concurrency`.

### Errors

Binding rules: [Article 5](errors.md#article-5-errors-are-values); design:
[ERROR-HANDLING-PLAN.md](../../../docs/plans/ERROR-HANDLING-PLAN.md); every code: [ERROR-CATALOG.md](../../../docs/reference/ERROR-CATALOG.md).

A code is `<CAT>-<SVC>-<NNNN>` and comes only from the owner's catalog, through the tool (step by step, retiring a code
and a new owner: [Recipe M](recipes/m-error-code.md)):

```bash
# from the repository root: allocates BUS-SAL-<next>, writes the catalog, regenerates SalesErrorCodes.g.cs,
# the frontend's errorCodes.ts and messages.*.json, and docs/reference/ERROR-CATALOG.md
dotnet run --project backend/Tools/ErrorCatalog -- add --owner SAL --category BUS --name Customer.Email.Taken \
  --kind Conflict --field Email --en "Another customer already uses this email." --ar "يوجد عميل آخر يستخدم هذا البريد الإلكتروني."
```

Reference: `Sales.Domain/Customers/CustomerErrors.cs` (the catalog `Sales.Domain/Errors/error-catalog.json`, generated
`SalesErrorCodes.g.cs` next to it):

```csharp
public static class CustomerErrors
{
    public const int NameMaxLength = 200;
    public static readonly Error NameRequired = SalesErrorCodes.Customer.Name.Required.ToError();
    public static readonly Error NameTooLong  = SalesErrorCodes.Customer.Name.TooLong.ToError(("max", NameMaxLength));
    public static readonly Error EmailTaken   = SalesErrorCodes.Customer.Email.Taken.ToError();
    public static Error TaxNumberVerificationUnavailable(string? errorId) =>
        SalesErrorCodes.Customer.TaxNumber.VerificationUnavailable.ToError() with { ErrorId = errorId };
    public static Error NotFound(CustomerId id) => SalesErrorCodes.Customer.NotFound.ToError();   // no id in the text
}
```

- The `*Errors` class keeps its place (Domain, next to the aggregate) and its API; its errors are built from the
  generated `ErrorCode` definitions with `ToError()`, `ToError(("max", 200))` for placeholders, `ToError("OtherField")`
  for another field than the catalog's default.
- `Error` carries `Code` (`BUS-SAL-0001`), `Name` (`Customer.Email.Taken`), `Type` (the kind), `Field`, `Message` (the
  English text, placeholders filled), `Params` and, for `Unavailable`, `ErrorId` (`with { ErrorId = … }`).
- A value object or a use case makes its errors the same way (`SalesErrorCodes.Customer.Email.Required.ToError(field)`
  in `Email.Create`); a shared value object takes a name of the owner's aggregate that uses it, never a bare
  `Email.Required`.
- There is no other way to make an `Error`: no public constructor, no string factory, and `Code` / `Type` / `Name`
  cannot be set outside `BB.Domain`. A site may refine the English `Message`, the `Field`, the `ErrorId` or add a
  support param with `with { … }` (Workflow's definition findings, Integration's connector reasons); a different meaning
  is a different catalog code (rule 5.4, `ErrorRulesTests`).
- An endpoint's OpenAPI text names a code from its definition (`$"code `{code.Code}` `{code.Name}`"`, as
  `CustomerEndpoints` does), never typed.
- A test asserts a code through the definition (`SalesErrorCodes.Customer.Email.Taken.Code`), never a new literal.

The kind (`ErrorType`) decides the HTTP status ([rule 5.5](errors.md#article-5-errors-are-values)).
The kinds a use case returns:

| `ErrorType` | HTTP | Use for |
|---|---|---|
| `Validation` | 400 | Bad input; set `field` |
| `Forbidden` | 403 | Not allowed for this record (the permission check itself is the pipeline's) |
| `NotFound` | 404 | The resource does not exist |
| `Conflict` | 409 | Uniqueness, stale version, wrong state (Integration's management API answers a stale version with `412`, section 8) |
| `Unprocessable` | 422 | Well-formed but refused on its merits (often by a third party) |
| `Unavailable` | 503 | A dependency did not answer; carry the `errorId` that was logged |

`Unauthenticated`, `PreconditionFailed`, `PreconditionRequired`, `PayloadTooLarge`, `UriTooLong`, `TooManyRequests` and
`Unexpected` are produced only by the building blocks' pipeline and exception handlers (`BB.Web` `PlatformProblems`,
`BB.Observability`). `ToProblem()` maps every kind through the table of rule 5.5 (`ErrorProblems.HttpStatus`,
checked against the tool's table by `ErrorCatalogTests`) and writes the section 6 shape: `codes`, `details` (`code`, `field`,
`params`), the first error's message as `detail`, field messages in `errors` for `400` / `409` / `422`, and the logged
`errorId` of a `503`.

The `field` name is the request property name (PascalCase, as in the C# record); the frontend maps it to the form field.

## 5. Application layer

Reference: `Sales.Application/Features/Customers`.

### Commands and queries

```csharp
public sealed record CreateCustomerCommand(string? Name, string? Email, string? Phone, Guid? DefaultWarehouseId = null);

public sealed class CreateCustomerCommandHandler(ICustomerRepository customers, IUnitOfWork unitOfWork, TimeProvider time /*, ... */)
{
    public async Task<Result<CustomerDto>> Handle(CreateCustomerCommand command, CancellationToken cancellationToken)
    {
        var created = Customer.Create(command.Name, command.Email, command.Phone, ..., clock.UtcNow);
        if (created.IsFailure) return Result.Failure<CustomerDto>([.. created.Errors]);

        if (await customers.EmailExistsAsync(created.Value.Email, excludeId: null, cancellationToken))
            return CustomerErrors.EmailTaken;

        customers.Add(created.Value);
        // outbox.Enqueue(...) / realtime.Changed(...) here: BEFORE the save
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // cache.InvalidateAsync(...) here: AFTER the save
        return created.Value.ToDto();
    }
}
```

Rules:

1. **No mediator.** A handler is a plain class with one `Handle(command, cancellationToken)` method, registered with
   `services.AddScoped<XHandler>()` in `Add<Svc>Application()`, and injected straight into the endpoint.
2. A command handler returns `Result` or `Result<TDto>`; it never returns an entity.
3. Order inside a command handler, always:
   1. load (return `NotFound` if missing);
   2. `Concurrency.Check(entity, command.Version)` for updates of `IVersioned` aggregates;
   3. call the aggregate (collect errors from every independent check and return them together);
   4. checks that need the database (uniqueness);
   5. calls to slow or external dependencies **last**, only when everything local passed;
   6. `outbox.Enqueue(...)`, `realtime.Changed(...)`, audit happen in the same unit of work;
   7. `await unitOfWork.SaveChangesAsync(...)` **once**;
   8. `await cache.InvalidateAsync(tags)` after the commit.
4. Queries go through a **read store** (`I<Aggregate>ReadStore`) that projects straight to DTOs with `AsNoTracking`;
   they never load aggregates.
5. Validation of a command that has no aggregate (maintenance, jobs) is a static `<Command>Validator.Validate(...)`
   returning `Result`.
6. DTOs are flat records of primitives (`Guid`, `string`, `DateTime`, `long Version`), mapped in `<Aggregate>Mapping.cs`
   with `ToDto()` extension methods. Enums leave as strings.
7. Cross-cutting ports come from `BB.Application`: `IOutbox`, `ICurrentUser`, `ICacheInvalidator`, `IRealtimeNotifier`,
   `IJobLock`, `IIdempotencyStore`, `CursorPage<T>`, `PagedResult<T>`. Service-specific ports go in `Abstractions/`.
8. Options classes (`CustomerOptions`) live next to the feature, with a `const string SectionName`; their values come
   from configuration, never hard-coded switches.
9. A business rule shared by several handlers of one feature is a static `<Name>Rule` class in the feature folder
   (`TaxNumberRule`, `DefaultWarehouseRule`, `CrmSyncRule`).
10. Application MUST NOT reference EF Core, ASP.NET, Kafka, Redis, `BB.Web`, `BB.Messaging`, `BB.Caching` or any
    `Platform.*` package (enforced by `LayerDependencyTests`).

### Lists and paging

| List | Type | When |
|---|---|---|
| Can grow without limit (customers, audit, calls log) | `CursorPage<T>(Items, NextCursor, TotalCount?)` | Keyset paging on an index; `includeTotal` only when asked; search by **prefix** so an index serves it |
| Small and bounded (warehouses, roles, users of an admin screen) | `PagedResult<T>(Items, TotalCount, Page, PageSize)` | Offset paging |

Page size is clamped (`Math.Clamp(pageSize, 1, MaxPageSize)`, max 100). An invalid cursor is a `Validation` error on
field `cursor`.

## 6. Infrastructure layer

Details for EF, migrations, caching and Oracle are in [data-persistence.md](data-persistence.md).

- `DependencyInjection.cs` exposes `Add<Svc>Infrastructure(configuration)`. When the service has a worker, split it
  like Sales: `Add<Svc>Persistence` (both hosts), `Add<Svc>KafkaConsumers` and `Add<Svc>Integration` (API only).
- Repositories are `internal sealed`, take the `DbContext`, and expose only what the domain port declares.
- `UnitOfWork` is a one-line wrapper of `DbContext.SaveChangesAsync`.
- Time is .NET's `TimeProvider`, registered as `TimeProvider.System` (the `SystemClock : IClock` adapters still in some services are G22).
- Adapters to other systems (Integration, MasterData) live in `AntiCorruptionLayer/<System>/` and translate the other
  system's model into this service's ports. The Application layer never sees an Integration or gRPC type.
- Ports that are optional per host get a no-op default with `TryAddSingleton` and are replaced by the real one with
  `services.Replace(...)` (see `NoTaxNumberVerifier`).

## 7. Api layer

### Endpoints

Reference: `Sales.Api/Endpoints/Customers/CustomerEndpoints.cs`.

```csharp
public static class CustomerEndpoints
{
    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/customers").WithTags("Customers");

        group.MapPost("/", CreateCustomer)
            .WithIdempotency()                                   // every Create*/Assign* POST, unless it returns a one-time secret (rule 7.3)
            .WithName("CreateCustomer")                          // operationId → generated TS function name
            .WithSummary("Create a customer")
            .WithDescription("... every status code and what it means ...")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .RequirePermission(SalesPermissions.CustomersManage); // ALWAYS last, ALWAYS present
        return app;
    }

    private static async Task<Results<Created<CustomerDto>, ProblemHttpResult>> CreateCustomer(
        CustomerRequest request, CreateCustomerCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new CreateCustomerCommand(request.Name, ...), cancellationToken);
        return result.IsSuccess ? TypedResults.Created($"/customers/{result.Value.Id}", result.Value) : result.ToProblem();
    }
}
```

Rules:

1. Minimal APIs only. One `<Aggregate>Endpoints` static class per aggregate, one `MapGroup` per resource
   (plural, kebab-case path: `/customers`, `/async-requests`).
2. Handlers are `private static` methods returning `Results<TSuccess, ProblemHttpResult>` built with `TypedResults`.
3. An endpoint method does three things only: build the command/query from the request, call the handler, map the
   result (`result.IsSuccess ? TypedResults.Ok(...) : result.ToProblem()`). No business `if`, no repository, no
   `DbContext`.
4. Every endpoint has `WithName`, `WithSummary`, a `WithDescription` that lists each non-200 status and its meaning,
   `Produces*` for each error status, and `[Description]` on parameters and request properties. The OpenAPI document is
   the contract the frontend is generated from.
5. HTTP verbs and answers:

   | Action | Verb | Success |
   |---|---|---|
   | List | `GET /things` | `200` with `CursorPage<T>` or `PagedResult<T>` |
   | Get one | `GET /things/{id:guid}` | `200` |
   | Create | `POST /things` + `.WithIdempotency()` | `201 Created` with location and the DTO |
   | Update (replace) | `PUT /things/{id:guid}` with `version` in the body | `200` with the DTO; `409` when the version is stale (Integration: `If-Match`, section 8) |
   | Delete | `DELETE /things/{id:guid}` | `204` |
   | Action on a resource | `POST /things/{id:guid}/<verb>` (`/enable`, `/replay`, `/cancel`) | `200` / `204` |
   | Bulk / operator action | `POST /things/<verb>` (`/republish`) | `202` / `200` |

6. Request bodies are `sealed record <Aggregate>Request` in `Requests/`, with `[property: Description(...)]` on every
   property. Update requests carry `long? Version`.
7. Route parameters are typed (`{id:guid}`). Query parameters are nullable (`int? pageSize`) with defaults applied in the
   endpoint.
8. Secrets are never returned. A one-time secret answer sets `Cache-Control: no-store`.
9. DTOs that drive buttons in the UI may carry `actions` computed from the caller's permissions and the row's state
   (see Integration's DTOs), so the screen does not repeat business rules.

### `Program.cs` order

Copy `Sales.Api/Program.cs`. The order matters:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddPlatformObservability("<svc>");                                  // first
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddServiceApiDocs(ApiTitle, "<one-line description>");
builder.Services.Add<Svc>Application();
builder.Services.Add<Svc>Infrastructure(builder.Configuration);
builder.Services.AddPlatformAuthentication(builder.Configuration);
builder.Services.AddPlatformAuthorization(builder.Configuration, <Svc>PermissionManifest.Declare);
builder.Services.AddPlatformRealtime(...);                                   // if it has realtime topics
builder.AddPlatformGrpcServer();                                             // if it serves gRPC

var app = builder.Build();
if (args.Contains("--migrate", StringComparer.Ordinal)) { await app.Services.Migrate<Svc>DatabaseAsync(); return; }

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();
if (app.Environment.IsDevelopment()) await app.Services.Migrate<Svc>DatabaseAsync();
app.MapServiceApiDocs(ApiTitle);
app.UsePlatformAuthentication();
app.MapGet("/health", ...).ExcludeFromDescription().AllowAnonymous();
app.MapPlatformReadiness();
app.Map<Aggregate>Endpoints();
app.VerifyEveryEndpointRequiresAPermission();                                // last before Run
app.Run();
```

`Program.cs` never calls `AddProblemDetails()` or `UseExceptionHandler()` (enforced), never reads secrets itself, and
holds no business code.

## 8. Concurrency, idempotency, consistency

- **Optimistic concurrency** for every aggregate edited in a form: implement `IVersioned`, map `Version` to
  `ROW_VERSION` with `.IsConcurrencyToken()`, run `Concurrency.Check(entity, command.Version)` first in the update
  handler, return `Version` in the DTO. A stale version is `409 SYS-PLT-0002`, a missing one `400 SYS-PLT-0003` (field
  `Version`); a lost race at save time also becomes `409 SYS-PLT-0002` (BB.Observability's exception handler), a unique
  index another request filled first `409 SYS-PLT-0008`. This is the reference wire contract (Sales, Inventory): the
  version travels in the request body.

  **Integration's management API** is the recorded second contract (`Integration.Api/Http/Preconditions.cs`,
  [INTEGRATION-PLAN.md](../../../docs/plans/INTEGRATION-PLAN.md) section 11). Answers that carry a record carry its `ETag` (the quoted
  version); a change sends it back in `If-Match`. A stale `If-Match` answers `412 Precondition Failed` (`SYS-PLT-0014`),
  a missing one on a route that requires it `428 Precondition Required` (`SYS-PLT-0013`), a malformed one `400`
  (`SYS-PLT-0015`), all through `PlatformProblems`; the screen treats a `412` as stale (`isStale`).
  Each route declares its rule with `.WithIfMatch()`; check it before generalizing: `PUT /partners/{id}` (`PutPartner`)
  and `SetBinding` use `.WithIfMatch(required: false)` because a request without the header creates the record, while
  an existing record still needs it (`428`). Do not mix the two contracts in one service; a new business service uses
  the reference.
- **Idempotency** for every create and assign POST except one that returns a one-time secret (below):
  `.WithIdempotency()` (BB.Web
  `Idempotency/IdempotencyEndpointExtensions.cs`). The key is scoped to user + path; a repeat gets the first answer back
  for 24 h (`Idempotent-Replayed: true`); the same key with another body is `422`; the same key while the first request
  runs is `409 SYS-PLT-0004` with `Retry-After`; the same key with another body `422 SYS-PLT-0007`, a missing required
  key `400 SYS-PLT-0005`, a malformed one `400 SYS-PLT-0006` (`PlatformProblems`). Needs `services.AddIdempotencyStore<TDbContext>(configuration)`
  and the `IdempotencyRecordConfiguration` in the `DbContext`. Decide three things separately (rule 7.3):

  | Decision | Default | Change it when | How |
  |---|---|---|---|
  | Is the header **required**? | No: a request without it skips the filter entirely (no claim, no replay; a retry runs again) | An operator action must never run twice by accident (job actions, Integration's management POSTs) | `.WithIdempotency(required: true)` (`400` without it); Integration: `WithRequiredIdempotencyKey()` |
  | May the **response be stored**? | Yes: the first answer that is not `5xx`, `408` or `429` is kept 24 h. The default path keeps a body of at most 64 KB (a larger one is not stored and the claim is released); the atomic path stores the body whatever its size | The response holds a secret shown once: leave the filter off (only `CreatePartnerKey` today), send no key from the frontend, and describe the endpoint as not idempotent | Entry with reason in `IdempotencyRulesTests.Exempt`; keep `Cache-Control: no-store` |
  | Must the **business write and the replay record commit atomically**? | No | A duplicate would do harm, and every write of the endpoint goes to the service's own `DbContext` | `.WithIdempotency(required, atomic: true)` (Workflow's endpoints), or a business uniqueness rule |

  **The failure window of the default path.** The filter first claims the key, then runs the endpoint (whose handler
  commits its own transaction), then stores the response in a second write. If the business write commits but storing
  the response fails (the error is logged and the claim released), the endpoint answers `5xx` after its commit, or the
  pod dies before the response is stored, then a retry with the same key **runs the work again** (at once, or once the
  stale claim expires). On the default path a `5xx`, `408`, `429` or a body over 64 KB is never stored, for the same
  effect. So reusing the key after a timeout normally returns the first answer, but the default path does **not**
  guarantee that the work ran exactly once: it protects against double submits and lost answers in the normal case,
  not against every crash. (`BB.Web/Idempotency/IdempotencyEndpointExtensions.cs`, `InvokeAsync`.)

  **The atomic variant** (`atomic: true`, `IAtomicIdempotency` registered by `AddIdempotencyStore`) opens one database
  transaction on the service's `DbContext`, locks the claim row, runs the endpoint and stores the response in that same
  transaction: either both commit or neither does. It has no 64 KB cap (`ExecuteAtomicAsync`;
  `IdempotencyTests.Atomic_replay_survives_a_failed_save_boundary_and_keeps_a_large_body` replays a 70,000-character
  body after a failed save). It fits only when the handler's writes (outbox rows included) all go
  through that `DbContext` and the handler calls nothing outside it that cannot be repeated.
  **A business uniqueness rule** (a unique index on a business key, such as Workflow's open case per `businessKey` or a
  job receipt per `JobId`) is the guarantee that does not depend on the HTTP layer at all; prefer it when the domain has
  a natural key, and use the HTTP key on top for a clean replayed answer.
- **One transaction per use case.** Never call `SaveChangesAsync` twice in one handler; never open a transaction by
  hand around several handlers.
- **External calls inside a use case** go last, after every local check, and the save waits for them only when the
  business needs the answer now (tax number). Otherwise enqueue an async request through the outbox (CRM sync).

## 9. Exposing a new service through the gateway

1. Add a route and a cluster in `backend/BFF/Web.Bff/appsettings.json`: copy the `sales` route with all its
   transforms (`PathRemovePrefix`, forwarded headers, `AuthorizationPolicy: default`) and the `-openapi` / `-swagger`
   routes.
2. Add its Swagger endpoint in `Web.Bff/Program.cs`.
3. In the service: `AddServiceApiDocs`, `UseGatewayForwardedHeaders`, `MapServiceApiDocs`.
4. Never route a gRPC port through Web.Bff (`GrpcRulesTests`). Kubernetes destinations use the chart's service name on
   the service port (`BffDeployRulesTests`).
5. Add the service to `frontend/orval.config.ts` and run `npm run generate:api -- --project <svc>`.

## 10. What not to do (backend)

- No controllers, MediatR, AutoMapper, FluentValidation, repositories that return `IQueryable`, generic repositories.
- No `try/catch` that swallows an exception or turns it into a success, and no catch-all (`catch (Exception)`) in a
  service: the building blocks handle the unexpected at each boundary (rule 5.7). Catch only a specific,
  known technical failure to translate it into a typed `Error` (and log it once with its error id): `catch (XException)`
  or `catch (Exception e) when (e is XException or YException)`. A gRPC call's failure is `exception.ToResult()`
  (messaging-integration.md «gRPC between our services»), a consumer's refusal is `return result;` (messaging-integration.md «Consuming (inbox)»), a job's is `result.ThrowIfFailed()` (background-jobs.md «Rules»).
  `ErrorRulesTests.No_catch_all_in_services` fails on any other catch-all outside its allowlist (a hosted loop, a
  partner's connector code, an after-the-fact log write: each entry with its reason).
- No static mutable state, no `Task.Run` fire-and-forget, no `async void`.
- No reading `IConfiguration` inside handlers: bind an options class at registration.
- No business logic in `Web.Bff`.
- No direct `HttpClient` to another of our services, no `GrpcChannel.ForAddress` (only `AddPlatformGrpcClient`).
- No new `BB.*` building block for something used by one service.
