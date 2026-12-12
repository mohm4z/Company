# The Company Engineering Constitution

This is the highest rule of the repository. Every person and every AI agent that writes code, tests, configuration or
documentation for Company follows it. Where another document, a comment, a habit or a model's own preference
disagrees with it, **this document wins**. The detailed rules for each layer are in the other files of
[`docs/knowledge-base/`](README.md); they apply these articles and never contradict them.

The words **MUST**, **MUST NOT**, **SHOULD** and **MAY** mean what RFC 2119 says. "Enforced by" names the test, build
setting or lint rule that fails when the article is broken; an article with no enforcement is enforced by review.

---

## Article 1. One way of doing each thing

1.1 There is one accepted way to do each kind of work in this repository: the way the reference slices do it. Before
writing anything, find the closest existing example and copy its shape:

| You are building | Copy |
|---|---|
| A business feature (CRUD, list, form) | Sales → Customers (`backend/Services/Sales`, `frontend/src/modules/sales/features/customers`) |
| A second, simpler aggregate | Inventory → Warehouses |
| Publishing an event | Inventory warehouse commands (`outbox.Enqueue…`) |
| Consuming an event | `Sales.Infrastructure/Messaging/Consumers/InventoryWarehouseEventsConsumer.cs` + `Sales.Application/IntegrationEventHandlers/Inventory/WarehouseEventsHandler.cs` |
| A synchronous service-to-service call | `Sales.Contracts/Protos` + `SalesInternalGrpcService` (gRPC through `BB.Grpc`) |
| Calling a third party | Sales tax-number verification through `Platform.Integration.Client` |
| A background job in a business service | `Sales.Worker` + `Sales.Infrastructure/Jobs/SalesJobs.cs` |
| Background processing inside an existing platform service | `Audit.Infrastructure/BackgroundJobs/AuditRetentionJob.cs` (`BackgroundService` + `IJobLock`), `Workflow.Infrastructure/Workers/WorkflowWorker.cs`: recorded platform differences ([01 §2.1](01-ARCHITECTURE.md#21-which-template-applies-where)) |
| A platform service with no data of its own | `backend/Platform/Notification` (Api, Contracts, client; no schema, no `DbContext`) |
| A feature that starts a workflow, works a human task or handles a workflow job or event | [Recipe L](12-RECIPES.md#recipe-l-using-the-workflow-engine-from-a-service) and `backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md` |
| An admin screen | `frontend/src/modules/authz-admin`, `frontend/src/modules/jobs` |

The Sales / Inventory shape (the layers of Article 4, one schema, the transactional inbox, a separate `<Svc>.Worker`)
is the template for **business services** and for platform services that own data. Where an existing platform service
differs, the difference is a recorded decision, listed in
[01-ARCHITECTURE.md §2.1](01-ARCHITECTURE.md#21-which-template-applies-where); copy that service only for the same kind
of need.

1.2 You MUST NOT introduce a new pattern, library, folder kind or framework when an existing one covers the need. A
new pattern is a decision (Article 12), not a coding choice.

1.3 You MUST NOT "improve" the style of code you are not asked to change. Consistency beats local taste.

## Article 2. Service boundaries

2.1 Every business capability belongs to exactly **one service**. A service owns its data, its rules, its
permissions, its events and its screens' API.

2.2 Every service that keeps data owns **one Oracle schema** and only that schema. A service MUST NOT read or write
another service's schema, and no two services share a table. A service with no data of its own (Notification) has no
schema and no `DbContext`; it is never given access to another service's schema instead.

2.3 A service MUST NOT reference another service's projects except its `*.Contracts` project or a `Platform.*.Client`
package. *Enforced by:* `<Service>.ArchitectureTests/LayerDependencyTests` (`Other_services_are_reached_only_through_their_contracts`),
`Solution.ArchitectureTests/IntegrationRulesTests`.

2.4 `BuildingBlocks/BB.*` are technical only. They MUST NOT reference a service or contain business rules.

## Article 3. How services talk

3.1 The default between services is **asynchronous Kafka through the transactional outbox** (`IOutbox`,
`BB.Messaging`). A service that needs another service's data keeps its own Kafka-fed copy (as Sales keeps warehouses).

3.2 **gRPC** (through `BB.Grpc`, service tokens, deadlines) is allowed only when the caller cannot continue without the
answer now. Chains of synchronous calls (A → B → C) MUST NOT be built without a reviewed decision.
*Enforced by:* `GrpcRulesTests` (only `BB.Grpc` creates channels; every gRPC service requires a service caller; no
gateway route reaches a gRPC port).

3.3 The browser calls every REST/JSON API through `Web.Bff` (`/api/*`, `/bff/*`, and Identity's sign-in pages under
`/identity/*`). No service's REST API is exposed to the browser directly. The **one** other browser route is the realtime
WebSocket `/hubs/notification`, served by Notification:

- locally, Vite proxies `/hubs` to Web.Bff, whose YARP route `notification-hubs` forwards it to Notification;
- in Kubernetes, the ingress sends `/hubs` straight to Notification, never through Web.Bff
  (`backend/Platform/Notification/deploy/helm/values.yaml`).

Because a browser cannot set an `Authorization` header on a WebSocket, Notification alone accepts the access token
from the `access_token` query parameter, and only for paths under `/hubs` when no header token is present
(`HubAccessTokenFromQuery`). The hub requires a valid token and checks the permission of every topic subscription. No
other host reads a token from a URL; a new browser route is a decision (Article 12).

3.4 Third parties are reached **only through the Integration service** (`Platform.Integration.Client`), and reach us
only through `Integration.Gateway`. A business service MUST NOT call an external HTTP endpoint itself.

3.5 An event is published **if and only if** the change was committed: `outbox.Enqueue(...)` and
`IRealtimeNotifier.Changed(...)` are called **before** `IUnitOfWork.SaveChangesAsync`, never after and never directly
to Kafka. A consumer whose handling changes the service's data derives from `KafkaInboxConsumer<TDbContext>` (exactly-once by
message id, `.dlq` on repeated failure). The only consumers without an inbox are those that change no data and for
which a duplicate is harmless, such as Notification's `RealtimeChangesConsumer` (a duplicate makes clients refetch
twice); each states that reason in its own documentation comment.

3.6 Events are contracts. Topic names end in `.v<n>`; within a version only optional fields are added; a breaking
change gets `.v<n+1>`; every event has a baseline sample. *Enforced by:* `EventContractTests` for the contracts
projects listed in its `ContractAssemblies` (a new producer's project must be added there), `KafkaDeployRulesTests`.
`Integration.Contracts` is not in that list yet and is checked by its own client tests (05 §3, README §5 G15). Full
rules: [docs/reference/EVENT-COMPATIBILITY.md](../reference/EVENT-COMPATIBILITY.md).

## Article 4. Layers inside a service

4.1 Every service that has business data has the same principal layers and the same dependency direction (a service
with no data, such as Notification, has only its `Api`, `Contracts` and client projects). This is a baseline, not the
full project list: a platform service may add recorded projects around it, such as Integration's gateway host and
connectors ([02 §1](02-BACKEND.md#1-service-skeleton), [01 §2.1](01-ARCHITECTURE.md#21-which-template-applies-where)):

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
| `Application` | One folder per command/query with its handler, DTOs, ports (`IUnitOfWork`, `IClock`, read stores), permission constants, integration-event handlers | EF Core, `DbContext`, ASP.NET, Kafka, Redis, `BB.Web`, `BB.Messaging` |
| `Infrastructure` | `DbContext`, EF configurations, repositories, read stores, caching decorators, migrations, Kafka consumers, anti-corruption adapters | HTTP endpoints, `BB.Web` |
| `Api` | `Program.cs`, minimal-API endpoints, request records, the permission manifest, gRPC services | Business rules, data access |

*Enforced by:* `LayerDependencyTests` in each service's `ArchitectureTests` (handlers only in Application, `DbContext`
only in Infrastructure, Domain types expose no EF/HTTP types).

4.2 Business rules live in the **aggregate**. Handlers orchestrate; endpoints only bind, call the handler and map the
result. An endpoint with an `if` about business data is a defect.

## Article 5. Errors are values

The full design and its reasons are [ERROR-HANDLING-PLAN.md](../plans/ERROR-HANDLING-PLAN.md) (D1–D18); every code
that exists is listed in [ERROR-CATALOG.md](../reference/ERROR-CATALOG.md).

5.1 Domain and application code return `Result` / `Result<T>` with `Error`s. They MUST NOT throw for an expected
outcome.

5.2 Every error code is **`<CAT>-<SVC>-<NNNN>`** (`BUS-SAL-0003`, regex `^(VAL|BUS|SEC|INT|SYS)-[A-Z]{3}-[0-9]{4}$`): a
category, the registered owner code (5.3) and a 4-digit number. The number is allocated by the tool per owner and
category from `0001` and is **never reused**: a code that is no longer produced is `retired`, never deleted or
renumbered, so a code means the same thing forever. Each code also has a readable **name**
`<Aggregate>.[<Field>.]<Reason>` in PascalCase (`Customer.Email.Taken`), unique within its owner: code reads the name
(`SalesErrorCodes.Customer.Email.Taken`), the wire, the logs and the user see the numbered code. The category allows only
some kinds (5.5):

| Category | Meaning | Allowed kinds |
|---|---|---|
| `VAL` | The input is wrong: missing, too long, bad format, out of range; usually tied to a field | `Validation` |
| `BUS` | A business rule refuses well-formed input: not found, already used, wrong state, not allowed for this record, refused on its merits | `NotFound`, `Conflict`, `Forbidden`, `Unprocessable` |
| `SEC` | Authentication and authorization: not signed in, no permission, locked account, too many attempts | `Unauthenticated`, `Forbidden`, `TooManyRequests` |
| `INT` | A dependency or third party: unavailable, timed out, circuit open, refused by the partner, not configured | `Unavailable`, `Unprocessable`, `Conflict` |
| `SYS` | System and protocol: unexpected failure, stale version, idempotency key, precondition header, payload or URI too large, malformed request, rate limit, no route | `Validation`, `Conflict`, `Unprocessable`, `PreconditionFailed`, `PreconditionRequired`, `PayloadTooLarge`, `UriTooLong`, `TooManyRequests`, `Unexpected`, `NotFound` |

`SYS` + `Validation` is only for protocol input (a malformed body, a bad `Idempotency-Key` or `If-Match` header), never
for a business field; `SYS` + `NotFound` only for "no such route"; `SYS` + `Unprocessable` only for an `Idempotency-Key`
reused with a different request (plan E1, As built).

5.3 Every owner of codes has one registered 3-letter code. A new owner is added to this table **and** to
`backend/error-catalogs.json` in the same pull request as its first catalog. `ITG`, not `INT`, so the owner is never
confused with the category.

| Code | Owner | Catalog |
|---|---|---|
| `PLT` | Platform building blocks (`BB.Domain`, `BB.Web`, `BB.Observability`, `BB.Grpc`, `BB.Messaging`, `BB.Security`) | `backend/BuildingBlocks/BB.Domain/Errors/error-catalog.json` |
| `JOB` | Background jobs (`BB.Jobs`: the job management API of every worker) | `backend/BuildingBlocks/BB.Jobs/Errors/error-catalog.json` |
| `BFF` | `Web.Bff` | `backend/BFF/Web.Bff/Errors/error-catalog.json` |
| `SAL` | Sales | `backend/Services/Sales/src/Sales.Domain/Errors/error-catalog.json` |
| `INV` | Inventory | `backend/Services/Inventory/src/Inventory.Domain/Errors/error-catalog.json` |
| `IDN` | Identity | `backend/Platform/Identity/src/Identity.Domain/Errors/error-catalog.json` |
| `AZN` | Authorization | `backend/Platform/Authorization/src/AuthZ.Domain/Errors/error-catalog.json` |
| `AUD` | Audit | `backend/Platform/Audit/src/Audit.Domain/Errors/error-catalog.json` |
| `NTF` | Notification (only once it has codes) | `backend/Platform/Notification/src/Notification.Api/Errors/error-catalog.json` |
| `WFL` | Workflow | `backend/Platform/Workflow/src/Workflow.Domain/Errors/error-catalog.json` |
| `ITG` | Integration (management API, gateway, invocation) | `backend/Platform/Integration/src/Integration.Domain/Errors/error-catalog.json` |

Every owner but `NTF` has its catalog at this path; `NTF`'s is created there when Notification first reports a code of
its own. A new owner follows [Recipe M](12-RECIPES.md#recipe-m-a-new-error-code).

5.4 The owner's **catalog** (`error-catalog.json`: code, name, kind, default field, English and Arabic message,
placeholder names, state) is the only source of codes, and the **tool** is the only way to give a number:

```bash
dotnet run --project backend/Tools/ErrorCatalog -- add --owner SAL --category BUS --name Customer.Email.Taken \
  --kind Conflict --field Email --en "Another customer already uses this email." --ar "يوجد عميل آخر يستخدم هذا البريد الإلكتروني."
dotnet run --project backend/Tools/ErrorCatalog -- retire --code BUS-SAL-0001
dotnet run --project backend/Tools/ErrorCatalog -- generate    # also: init (a new owner's catalog), check
```

- Nobody types a code or a number by hand, in C#, TypeScript, tests or documents; code uses the generated definitions.
- The tool generates, and the repository keeps, `<ClassName>.g.cs` next to each catalog, the frontend's
  `src/shared/api/generated/errors/errorCodes.ts`, `messages.en.json`, `messages.ar.json`, and
  `docs/reference/ERROR-CATALOG.md`. Generated files are never edited.
- An `Error` is made from a generated `ErrorCode`: `PlatformErrorCodes.Concurrency.Conflict.ToError()`,
  `SalesErrorCodes.Customer.Name.TooLong.ToError(("max", 200))`. `Error` has no public constructor and no string
  factory, and its code, kind and name cannot be changed outside `BB.Domain` (a site may give a more precise English
  message, another field, the error id it logged or a `vendorCode` param with `with { … }`). Only the generated files
  create an `ErrorCode`; a test may make a test-only one, never with a typed code.
- Messages are for the end user, in English **and** Arabic: short, polite, say what to do. Never personal data, a
  secret, a type name, a stack trace or SQL. Values go in `{camelCase}` placeholders, carried in `Error.Params`.
- `detail` and `errors` of an answer stay English; the user sees the catalog message of the **code** in their
  language, from the generated bundles.

5.5 The HTTP status follows from the error's **kind** (`BB.Domain.ErrorType`) through this one closed table; no other
status is used for a failure (no `502` / `504`: a dependency's timeout is `Unavailable`).

| Kind | HTTP | Produced by |
|---|---|---|
| `Validation` | 400 | use cases (`VAL`); the pipeline (`SYS`: malformed body, bad header) |
| `Unauthenticated` | 401 | the pipeline only (JWT, session, sign-in) |
| `Forbidden` | 403 | the pipeline (`SEC`); use cases (`BUS`: not allowed for this record) |
| `NotFound` | 404 | use cases (`BUS`); the pipeline (`SYS`: no route) |
| `Conflict` | 409 | use cases (`BUS`); the pipeline (`SYS`: concurrency, duplicate key, idempotency) |
| `PreconditionFailed` | 412 | the pipeline only (Integration's `If-Match`) |
| `PayloadTooLarge` | 413 | the pipeline only |
| `UriTooLong` | 414 | the pipeline only (partner gateway) |
| `Unprocessable` | 422 | use cases (`BUS`, `INT`: refused on its merits); the pipeline (`SYS`: idempotency key reused) |
| `PreconditionRequired` | 428 | the pipeline only |
| `TooManyRequests` | 429 | the pipeline only (rate limiters), with `Retry-After` |
| `Unexpected` | 500 | the exception handlers only, with `errorId` |
| `Unavailable` | 503 | use cases (`INT`); the pipeline (`SYS`); `errorId` when one was logged |

When a result holds several errors, the status is the most severe: `Unexpected` > `Unavailable` > `Forbidden` >
`NotFound` > `Conflict` > `Unprocessable` > `Validation` (the pipeline-only kinds sit where their check runs; the full
order is `ErrorProblems`', plan E2 As built).

5.6 Every non-2xx answer of every host is RFC 9457 Problem Details with `type`, `title`, `status`, `detail`, `codes`
(every code of the answer), `details` (per error: `code`, `field`, `params`), `traceId`, plus `errors` (field → English
messages) for field errors and `errorId` for `500` and a logged `503`. It is built only by `BB.Web` (`result.ToProblem()`,
`PlatformProblems`) or `BB.Observability` (exception handler, status-code pages); no endpoint builds a problem by hand and
a `Program.cs` MUST NOT set up its own problem details or exception handler. The table, the titles and the shape live in
`BB.Observability`'s `ErrorProblems` (`ToProblem()` and `PlatformProblems` build on it); an answer that reaches the host's
problem details without a code (the pipeline's empty `401` / `403` / `404` / `405` / `413` / `429`, a `5xx`) gets the
platform code of its status. A host without `BB.Web` (Web.Bff, Integration.Gateway, a `Platform.*.Client` package)
builds its answers with `ErrorProblems.Create(...)` in one small class listed, with its reason, in `ErrorRulesTests`.

5.7 Exceptions are for the unexpected only, and each boundary handles them **once**, in a building block: HTTP
(`BB.Observability`: `500` + `SYS-PLT-0001` + error id), gRPC server and client (`BB.Grpc`), Kafka consumers
(`BB.Messaging`: retries, then `.dlq`), job runs (`BB.Jobs`), outbound integration calls (Integration's invokers).

- Never catch `Exception` (or a base type) in a service to hide it. A service may catch only a **specific** exception
  that it turns into a defined `Error` (a driver's timeout into an `INT` `Unavailable`), and logs it once with an error id.
- No service defines exception types for business outcomes.
- An exception message never reaches a client, a partner, a Kafka header or a job's visible message.
- Every unexpected failure is logged once, where it becomes a standard failure, with its error id
  ([07](07-OBSERVABILITY.md)).

*Enforced by:* `Solution.ArchitectureTests/ErrorCatalogTests` (`Catalogs_are_valid`: format, categories and kinds, owner,
duplicate code or name, number gaps, both messages and their placeholders; `Generated_files_are_current`;
`Every_catalog_is_registered`; `Owner_registry_matches_the_constitution`: the table of 5.3 and
`backend/error-catalogs.json` agree; `The_runtime_status_table_is_the_tool_table`), `BB.Web.Tests/ProblemDetailsShapeTests` and
`BB.Observability.Tests/ProblemDetailsAnswerTests` (every kind's status, the 5.6 shape, a platform code on every answer
of the pipeline, `errorId` on a `500`), the tool's own `ErrorCatalog.Tests`, the compiler (a code that is not in a catalog
has no definition), and `ObservabilityRulesTests` (`No_host_program_sets_up_problem_details_or_exception_handling_itself`).
`ErrorRulesTests` (`Errors_come_only_from_catalog_definitions`: no typed code, no string factory, no `new ErrorCode(`
outside the generated files and tests, `Error` closed by the compiler; `No_hand_made_problem_answers`: no
`Results.Problem`, `new ProblemDetails`, bare error status and the like outside `BB.Web` / `BB.Observability` and an
allowlist with a reason per entry; `No_catch_all_in_services`: no bare `catch` or `catch (Exception …)` without a `when`
filter that names the specific types (`when (e is X or Y)`) in `Services/`, `Platform/` and `BFF/`, outside an allowlist
with a count and a reason per file: hosted loops, a partner's connector code, after-the-fact log writes, filters whose
predicate names the types). `BB.Grpc.Tests`, `BB.Messaging.Tests` `DeadLetterTests`, `BB.Jobs.Tests`
`JobDispatcherTests` and `BB.Observability.Tests` `ErrorCodeObservabilityTests` prove that the code and the error id
travel over gRPC, to `.dlq`, onto a job run, onto the request line and into the failure counter.

## Article 6. Security by default

6.1 An endpoint is protected according to **who calls it**. The default, for every endpoint a person reaches through
the gateway (every business API, every platform admin API, every worker's job API), is a valid user token **and** a
permission: `.RequirePermission(...)`. The only other policies are these, each bound to its caller:

| Endpoint kind | Caller | Protection | Where |
|---|---|---|---|
| User-facing API (**the default**) | the SPA through Web.Bff, with the user's token | JWT (`BB.Security`) + `.RequirePermission(...)` | every `*.Api` / `*.Worker` HTTP endpoint |
| Internal gRPC | another of our services | service token with a scope: `.RequireServiceCaller("<svc>.internal")`; no gateway route or ingress reaches the gRPC port | `MapPlatformGrpcService<T>()` |
| Partner webhook or query | a registered partner | `X-Partner-Key` + timestamp window + HMAC signature and a per-partner rate limit, only on `Integration.Gateway`'s own host. Problem Details answers that never carry our internal reason: a failed authentication is a generic `401`; a signed query the partner may not ask is `403`; over the limit `429` with `Retry-After`; webhook input errors `400` / `413`; a query string over 2 KB `414` ([04 §6](04-SECURITY-AND-PERMISSIONS.md#6-secrets-and-sensitive-data) rule 5) | `PartnerWebhookEndpoints`, `PartnerQueryEndpoints` |
| Sign-in and token lifecycle | a browser without a valid token yet | `.AllowAnonymous()` + Web.Bff rate limits, each with its own partition: `/bff/auth/login` per IP, `/bff/auth/token` per sign-in cookie (IP without one), `/bff/auth/refresh` per session (IP without one), password posts per account (IP without one) under a per-IP ceiling ([04 §5](04-SECURITY-AND-PERMISSIONS.md#5-the-gateway-webbff)); `/bff/auth/logout` anonymous so an expired session can still sign out; Identity's OpenID Connect endpoints and `/account/*` (password check, lockout) | `Web.Bff/Auth/AuthEndpoints.cs`, `Web.Bff/RateLimiting/AuthRateLimiting.cs`, `Identity.Api/Endpoints/Connect`, `Account` |
| Liveness, readiness, OpenAPI document | Kubernetes, tooling | anonymous; `/health` excluded from the API document; Swagger UI only in Development | `/health`, `/health/ready`, `MapServiceApiDocs` |
| Metrics | Prometheus inside the cluster | answered only to a direct request: any forwarding header gives `404`, so never through the ingress or Web.Bff | `/metrics` (`PlatformMetrics.ScrapePath`) |
| Realtime hub | the SPA | user token (`[Authorize]`), query-string token only under `/hubs` (Article 3.3), permission check per topic subscription | `Notification.Api` |
| The gateway's own endpoints | the SPA | `.RequireAuthorization()`; `/api/jobs/overview` lists only services the user may see | `/bff/auth/me`, `/bff/client-errors`, `/api/jobs/overview` |

A business endpoint MUST use the first row. `.AllowAnonymous()`, a bare `.RequireAuthorization()` or a custom scheme on
a business endpoint is a defect, whatever the reason given; a new kind of caller is a decision (Article 12).

*Enforced at startup by:* `app.VerifyEveryEndpointRequiresAPermission()`, called by Sales.Api, Inventory.Api, AuthZ.Api,
Audit.Api, Workflow.Api, Integration.Api and the Sales, Inventory and Integration workers: the host refuses to start
when an HTTP endpoint carries none of `.RequirePermission(...)`, `.AllowAnonymous()` or `.RequireServiceCaller(...)`. It
checks only that one marker is present, not that an `.AllowAnonymous()` is justified (review does). Identity.Api,
Notification.Api, Web.Bff and Integration.Gateway do not call it (README §5 G16) and rely on review and their own
tests.

6.2 Permissions are codes `<Service>.<Resource>.<Action>` (`Sales.Customers.View`, `Sales.Customers.Manage`), declared
by the service that enforces them, with English **and** Arabic names, and the same strings in the frontend.

6.3 Code MUST NOT check a role name. Code checks permissions only. Users get permissions only through roles.

6.4 The frontend's permission checks only show or hide. The API always enforces.

6.5 Fail closed: no token → `401`; no permission, unknown user or cold permission cache → `403`.

6.6 Secrets (passwords, keys, client secrets, connection strings of real environments) MUST NOT be committed,
logged, cached, put in a URL or returned by an API. One exception: an endpoint that **issues** a new secret returns it
once, in its creation answer, and never again (today only `CreatePartnerKey`: `Cache-Control: no-store`, no
idempotency filter, no key sent by the frontend; Article 7.3). No API returns an existing secret, and none lets a
secret be read back after it was set. Development throwaway values live only in `appsettings.Development.json`.

6.7 The access token lives in memory in the browser, never in `localStorage`; the refresh token lives only in an
HttpOnly cookie set by `Web.Bff`.

## Article 7. Data changes are safe and traceable

7.1 One use case = one `SaveChangesAsync` = one transaction. The change, its outbox rows, its audit entries and its
realtime messages commit together.

7.2 Every aggregate a person edits in a form implements `IVersioned`; update handlers run `Concurrency.Check(...)` first,
and the row version is the EF concurrency token. A stale edit is refused, never silently overwritten. Two wire
contracts exist ([02 §8](02-BACKEND.md#8-concurrency-idempotency-consistency)): the reference (Sales, Inventory) sends
`Version` in the request body and answers `409 SYS-PLT-0002` (`Concurrency.Conflict`; a missing version is `400 SYS-PLT-0003`); Integration's management API sends the loaded
version in `If-Match` and answers `412` when it is stale and `428` when a route that requires it gets none. A new
business service follows the reference. The screen shows the conflict, reloads the record and lets the person make the
change again on its current version.

7.3 Every `Create*` / `Assign*` POST takes an `Idempotency-Key` (`.WithIdempotency()`), and the frontend sends one with
`useIdempotencyKeys()`, **except** an endpoint that issues a one-time secret (only `CreatePartnerKey` today): it has
no filter and its frontend mutation sends no key, because a replayed answer would disclose the secret a second time
(see the second decision below). Three things are decided for each create endpoint
([02 §8](02-BACKEND.md#8-concurrency-idempotency-consistency)):

- **Is the header required?** Optional by default; `.WithIdempotency(required: true)` (Integration:
  `WithRequiredIdempotencyKey()`) for operator actions that must never run twice by accident.
- **May the response be stored?** The filter keeps the first response, body included, for 24 h to replay it. An
  endpoint whose response carries a secret shown only once MUST NOT take the filter. Today that is only
  `CreatePartnerKey` (`PartnerEndpoints.CreateKey`), exempted in `IdempotencyRulesTests` and described as not idempotent
  (a retry makes a second key, which the operator revokes). Its `Cache-Control: no-store` stops browsers and proxies from
  keeping the secret; it does **not** stop the server-side filter from storing the response, which is why the filter is
  left off. A new exemption needs all three: a one-time secret in the response, an entry with its reason in
  `IdempotencyRulesTests.Exempt`, and an endpoint description that says it is not idempotent.
- **Must the business write and the replay record commit together?** By default they do not, so a retry can run the
  work again in a narrow failure window. Use `.WithIdempotency(required, atomic: true)` or a business uniqueness rule
  when a duplicate would do harm.

*Enforced by:* `IdempotencyRulesTests` (every create has the filter unless exempt); the third decision by review.

7.4 Business entities are audited (`builder.IsAuditable(...)` in their EF configuration); secret or noisy columns are
marked `.IsNotAudited()`.

7.5 Schema changes are EF migrations of the owning service only. Migrations run in Development on start and, in every
other environment, only through `--migrate` in the Helm pre-upgrade Job. A pod in production never migrates.

7.6 Time comes from `IClock` / `TimeProvider`, stored as UTC. Code MUST NOT call `DateTime.Now` or `DateTime.UtcNow` in
Domain or Application.

## Article 8. The frontend is a set of isolated modules

8.1 Every screen lives in `frontend/src/modules/<module>/features/<feature>/` (a vertical slice), created with the
generators (`npm run generate:module`, `npm run generate:feature`), never by hand.

8.2 A module MUST NOT import another module or `src/app/`. `src/shared/` MUST NOT import a module. *Enforced by:* ESLint
boundaries (`npm run lint`).

8.3 The backend is called only through the generated orval clients, wrapped in React Query hooks in the feature's
`api/` folder. Nobody edits `src/shared/api/generated/`. One approved exception: the call to Web.Bff's own
`GET /api/jobs/overview` is written by hand (`modules/jobs/shared/api/jobsOverview.ts`), because Web.Bff publishes no
OpenAPI document for it ([06 §5](06-FRONTEND.md#5-calling-the-backend)). Every service API still uses a generated
client.

8.4 Every visible text goes through i18n, in Arabic (the default, RTL) and English. Styles use the shared tokens and
logical properties only (no `left` / `right`). *Enforced by:* stylelint.

## Article 9. Observability is part of the feature

9.1 Code logs with `ILogger<T>` and **message templates** only, never string interpolation. *Enforced by:* `CA2254` as
an error in `Directory.Build.props`. Only `BB.Observability` references Serilog or Elastic packages.

9.2 Logs MUST NOT contain request/response bodies, headers, tokens, cookies, passwords, connection strings, or personal
data beyond `user.id`.

9.3 Every host calls `AddPlatformObservability("<service>")` and `UsePlatformObservability()`.
*Enforced by:* `ObservabilityRulesTests`.

9.4 A new metric is created on a `Meter` whose name starts with `Company.` (BB.Observability exports every `Company.*`
meter). An alert or a dashboard panel uses the **Prometheus series**, not the instrument name: meter `Company.Messaging`,
instrument `company.outbox.oldest_pending_age` (unit `s`) → series `company_outbox_oldest_pending_age_seconds`
([07 §5](07-OBSERVABILITY.md#5-metrics)). *Enforced by:* `MetricsDeployRulesTests`, which checks that every `company_*`
and `integration_*` series in `alerts.yaml` and the dashboard matches an instrument name in code with a known suffix. It
does not check the meter name or the live `/metrics` output; check those by hand.

## Article 10. Everything ships through the same pipeline

10.1 Every deployable has a Dockerfile under its service's `deploy/` (non-root, read-only file system) and is
deployed with the one shared Helm chart `backend/deploy/helm/platform-service`, with at least two pods and a
PodDisruptionBudget. *Enforced by:* `DeployRulesTests`, `BffDeployRulesTests`.

10.2 Infrastructure is code: Kafka topics and users in `backend/deploy/kafka` **and** `backend/docker-compose.kafka.yml`,
each topic with its `.dlq` twin; alerts and dashboards in `backend/deploy/observability`. Nothing is created by hand in a
real environment. *Enforced by:* `KafkaDeployRulesTests`.

10.3 Every service is safe with many pods: no in-memory state that must be shared, no "only one pod does X" without
`IJobLock` / the outbox lock, caches invalidated through the backplane.

## Article 11. Quality gates

11.1 The build has `TreatWarningsAsErrors`, nullable reference types on, and central package versions
(`Directory.Packages.props`). A warning is a failure; you MUST NOT suppress it to make the build pass without a written
reason next to the suppression.

11.2 Work is done only when all of these pass locally:

```bash
# backend/
dotnet build Company.sln
dotnet test Company.sln
# frontend/
npm run typecheck && npm run lint && npm test && npm run build
```

11.3 Every feature ships with tests: domain/application tests for its rules, and a `<feature>.test.tsx` for its
screen. A bug fix ships with a test that failed before the fix.

11.4 You MUST NOT delete, skip or weaken a test or an architecture rule to make your change pass. If a rule is wrong,
change it by decision (Article 12) in its own commit.

## Article 12. Changing the rules

12.1 The rules change only by a written decision: a pull request that changes this knowledge base, explains why, and
updates the enforcement (test, lint rule) in the same change.

12.2 A bigger design (a new service, a new building block, a new kind of infrastructure) starts with a plan document in
`docs/plans/<NAME>-PLAN.md`, written in English, with decisions, phases and "as built" notes, like the existing plans.

12.3 When the code and this knowledge base (or any other document) disagree, do not silently follow either. Decide
whether the document is wrong, the code is wrong, or the difference is an approved exception, and act as
[README §3](README.md#3-order-of-authority-and-resolving-conflicts) says for that case.

12.4 Every document in `docs/` MUST live in the folder of its kind: `knowledge-base/` (these rules), `plans/` (design
plans), `status/` (living status trackers), `reference/` (standing operational references), `architecture/`
(diagrams), `reviews/readiness/` and `reviews/pull-requests/` (reviews and their fix reports). Nothing but the index
`docs/README.md` sits directly in `docs/`, and no file or folder name has a space. A new kind of document is a decision
(12.1): its folder is added to [`docs/README.md`](../README.md), to the test and to this article together. Documents of
one service stay in that service's own `docs/` folder.
*Enforced by:* `DocsLayoutTests`.

## Article 13. Rules for AI agents

13.1 Read [`README.md`](README.md) of this knowledge base and the layer file of the area you touch **before** writing
code. Re-read the reference slice of Article 1.1 for the kind of work you do.

13.2 Do only what was asked. Do not rename, reformat, reorganise or "clean up" code outside the task.

13.3 Never invent an API, package, configuration key, folder or permission. Look it up in the code; if it does not
exist, say so and propose it.

13.4 Never weaken security, tests, analyzers or lint rules to make something pass. Never commit secrets.

13.5 Before saying "done", run the commands of Article 11.2 for the parts you changed and report their real result,
including failures.

13.6 Write documentation, code, comments, commit messages and plans in **English**. Talk to the developer in the
language they use.

13.7 When in doubt between two ways, choose the one the reference slice uses. When there is no reference, stop and
ask.
