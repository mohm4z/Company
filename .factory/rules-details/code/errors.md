# Errors

How a failure is declared, returned and answered in this codebase: the catalog of each owner, the tool that writes it,
the status of each kind and the shape of the answer. The rule is `.claude/rules/code-rules.md` «Errors»; a new code is
[Recipe M](recipes/m-error-code.md).

## Article 5. Errors are values

The full design and its reasons are [ERROR-HANDLING-PLAN.md](../../../docs/plans/ERROR-HANDLING-PLAN.md) (D1–D18); every code
that exists is listed in [ERROR-CATALOG.md](../../../docs/reference/ERROR-CATALOG.md).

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
its own. A new owner follows [Recipe M](recipes/m-error-code.md).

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
  ([07](observability.md)).

*Enforced by:* `Solution.ArchitectureTests/ErrorCatalogTests` (`Catalogs_are_valid`: format, categories and kinds, owner,
duplicate code or name, number gaps, both messages and their placeholders; `Generated_files_are_current`;
`Every_catalog_is_registered`; `Owner_registry_matches_the_rules`: the table of 5.3 and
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
