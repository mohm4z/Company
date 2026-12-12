# Error Handling and Error Codes Plan

| | |
|---|---|
| Status | **E0–E6 done** (rules, `BB.Domain` model, the catalog tool, the `PLT` catalog; the building blocks' HTTP answers follow §5 / §6; catalogs of Sales, Inventory, Identity, Authorization, Audit, BB.Jobs, Web.Bff, Workflow and Integration; string factories removed, `ErrorRulesTests` on; codes and error ids travel over gRPC, to `.dlq`, onto job runs, onto the request line and into a failure counter; `No_catch_all_in_services` on; the React app shows the catalogs' Arabic and English messages through one generic mapping and one presenter, no per-feature code maps). E7 to do. |
| Date | 2026-12-12 |
| Branch | `feature/error-handling` (from `main` @ `b3a4355`) |
| Scope | One standard for every failure the platform reports: **error codes** (format, categories, service prefixes, numbering, one catalog per owner, a tool that allocates and generates), **HTTP status codes** (one closed table), **the Problem Details answer** (one shape for every non-2xx), **exception handling at every boundary** (HTTP, gRPC, Kafka consumers, background jobs, outbound integration calls), the **frontend** (generated codes and Arabic/English messages, one generic mapping) and the **rules** (Constitution Article 5, layer files, architecture tests) |
| Target | Every service, building block, worker, Web.Bff and the React app |
| Related | Constitution Article 5, [02-BACKEND.md §4](../knowledge-base/02-BACKEND.md), [05-MESSAGING-AND-INTEGRATION.md](../knowledge-base/05-MESSAGING-AND-INTEGRATION.md), [06-FRONTEND.md](../knowledge-base/06-FRONTEND.md), [07-OBSERVABILITY.md](../knowledge-base/07-OBSERVABILITY.md), [LOGGING-PLAN.md](LOGGING-PLAN.md) (error id), [INTEGRATION-PLAN.md](INTEGRATION-PLAN.md) |

The plan in one paragraph: today an error code is a free string that each developer types (`Customer.Email.Taken`,
`role.name_required`, `jobs.run.not-retryable`), so the codes have three styles, no owner prefix, no list anywhere and
no check. From now on an error code is a short, readable, numbered identifier **`<CAT>-<SVC>-<NNNN>`** (for example
`BUS-SAL-0003`: a **bus**iness rule of **Sal**es, number 3). The category says what kind of failure it is, the
service code says who owns it, the number is **allocated by a tool**, never typed by a person. Every owner keeps its
codes in one **catalog file** (code, readable name, kind, field, English and Arabic message). The tool generates from
the catalogs the C# definitions the code must use, the TypeScript constants and the i18n messages the frontend uses,
and the reference page `docs/reference/ERROR-CATALOG.md`. A test fails when anything is out of step. The HTTP status
of an error follows from its **kind** through one closed table, and every non-2xx answer of every host has the same
RFC 9457 Problem Details shape with its codes. Unexpected exceptions are handled once per boundary by a building block,
never by a service.

---

## Contents

1. [Decisions](#1-decisions)
2. [Where we start from](#2-where-we-start-from)
3. [The error code](#3-the-error-code)
4. [The catalog and the tool](#4-the-catalog-and-the-tool)
5. [Error kinds and HTTP status codes](#5-error-kinds-and-http-status-codes)
6. [The Problem Details answer](#6-the-problem-details-answer)
7. [Exception handling at every boundary](#7-exception-handling-at-every-boundary)
8. [Integration and third-party codes](#8-integration-and-third-party-codes)
9. [Frontend](#9-frontend)
10. [Observability](#10-observability)
11. [Rules and enforcement](#11-rules-and-enforcement)
12. [Migration of the existing codes](#12-migration-of-the-existing-codes)
13. [Phases and deliverables](#13-phases-and-deliverables)
14. [Still open](#14-still-open)
15. [Out of scope](#15-out-of-scope)

---

## 1. Decisions

| # | Decision | Reason |
|---|---|---|
| D1 | An error code is `<CAT>-<SVC>-<NNNN>`: a 3-letter category, a 3-letter owner code, a 4-digit number (`BUS-SAL-0003`, `VAL-IDN-0007`, `INT-ITG-0002`, `SYS-PLT-0001`). Regex `^(VAL\|BUS\|SEC\|INT\|SYS)-[A-Z]{3}-[0-9]{4}$`. | Asked by the product owner: a code a person can read on the phone ("BUS-SAL-0003"), that says at once what kind of failure it is and who owns it. Fixed length, upper case, no punctuation but `-`: safe in logs, URLs, tickets and both languages. |
| D2 | Five categories, closed: `VAL` validation, `BUS` business rule, `SEC` security, `INT` integration and dependencies, `SYS` system and protocol (§3.2). A category allows only some kinds (§5). | Few enough to remember; each maps to a different reaction (fix the input, follow the rule, sign in / ask for access, try later, call support). |
| D3 | Every owner has one registered 3-letter code (§3.3). A new owner is added to the registry in the Constitution in the same PR as its first catalog. | No two services can produce the same code; a code tells support which team owns it. |
| D4 | The number is allocated by the tool (`error-catalog add`), per owner and category, from 0001 upwards. A number is **never reused**: a code that is no longer produced stays in the catalog as `retired`. | Nobody invents numbers; a code means the same thing forever, also in old logs, tickets and screenshots. |
| D5 | Every code also has a **readable name** `<Aggregate>.[<Field>.]<Reason>` in PascalCase (`Customer.Email.Taken`), unique within its owner. The name is what code reads (`SalesErrors.Customer.Email.Taken`); the numbered code is what goes on the wire, in logs and to the user. | Numbers for people and machines, names for developers: the C# and TypeScript never contain a magic number or string. |
| D6 | One catalog file per owner (`error-catalog.json`) is the single source of truth: code, name, kind, default field, English and Arabic message, state. Everything else is **generated** and checked in: the C# definitions, the TypeScript constants and message bundles, `docs/reference/ERROR-CATALOG.md`. | Same model as the orval clients: generated, checked in, reviewable in the diff, never edited by hand. A drift test fails when a generated file is stale. |
| D7 | The tool is a console project `backend/Tools/ErrorCatalog` (`add`, `retire`, `generate`, `check`), System.Text.Json only, no new package. | `Tools/` already holds non-deployed projects (MockPartner); JSON needs no new library (Constitution 1.2). |
| D8 | `Error` instances are made only from a generated `ErrorCode` definition. The string-taking factories `Error.Validation("...")` etc. are removed once every code is migrated. | A code that is not in a catalog cannot be produced: the compiler enforces the catalog. |
| D9 | The HTTP status follows from the error's **kind** through one closed table (§5). Kinds a use case may return: `Validation`, `NotFound`, `Conflict`, `Forbidden`, `Unprocessable`, `Unavailable`. Kinds only the pipeline produces: `Unauthenticated`, `PreconditionFailed`, `PreconditionRequired`, `PayloadTooLarge`, `UriTooLong`, `TooManyRequests`, `Unexpected`. | One place decides every status; `Forbidden` closes the gap where Workflow returns `Conflict` and then turns it into 403 by hand. |
| D10 | Every non-2xx answer of every host is RFC 9457 Problem Details with `status`, `title`, `detail`, `codes`, `details`, `traceId`, plus `errors` for field errors and `errorId` for `500` / `503` (§6). It is built only by `BB.Web` (`ToProblem()`, `PlatformProblems`) or `BB.Observability` (exception handler, status-code pages). | The frontend, support and partners read one shape; no endpoint builds a problem by hand. |
| D11 | The `detail` and `errors` texts stay English (developer and log language). The user sees the message the frontend takes from the generated bundle for the **code**, in Arabic or English. | The backend does not localize; Constitution 8.4 (every visible text through i18n) holds with no per-feature maps. |
| D12 | Messages may have named placeholders (`{max}`); the values travel in `details[].params`. Personal data and secrets never go in `params` or in `detail`. | Arabic and English need the same values; Constitution 9.2. |
| D13 | Exceptions are for the unexpected only. Each boundary (HTTP, gRPC server and client, Kafka consumer, job run, outbound integration call) has **one** handler in a building block that logs once with an error id and turns the failure into that boundary's standard failure with a `SYS` / `INT` code. A service never writes its own catch-all. | Constitution 5.1 / 5.4 applied to every boundary, not only HTTP. |
| D14 | Business failures cross gRPC as `google.rpc.Status` with an `ErrorInfo` (`reason` = code, `domain` = owner code, `metadata` = params) and `BadRequest` for fields; `BB.Grpc` converts both ways, so a gRPC client gets back the same `Error`. | The standard gRPC rich error model; no service-specific error messages in protos. |
| D15 | A third party's own code is never our code. It travels as `vendorCode` in `details[].params` (and in `IntegrationResultMessage.RejectionCode` as today); a business service that reacts to a vendor reason maps it to a code of its own catalog. | Our catalog stays ours and stable when a vendor changes its codes. |
| D16 | Codes are bounded (a few hundred), so the request log line carries `error.code` and a metric counts failed answers by code and status. | Support finds a user's failure by code; operations see the top codes. |
| D17 | Migration is done in one branch before production: every existing code gets a new numbered code, the frontend follows in the same PR. No alias period. | No production client depends on the old strings yet (only our own SPA); a compatibility layer would keep two systems alive. |
| D18 | Workflow's process-level `errorCode` (a definition routes a failed job on it, `FailJob.ErrorCode`, pattern `^[A-Z][A-Z0-9_]*$`) is **not** an API error code and is out of this plan. | It is process data written by definition authors, not a failure the platform reports. |

## 2. Where we start from

Verified in the code on 2026-12-12 (`main` @ `b3a4355`):

- `BB.Domain/Error.cs`: `Error(Code, Message, Type, Field)` with `ErrorId`, `ErrorType` = `Validation`, `NotFound`,
  `Conflict`, `Unprocessable`, `Unavailable`; factories take any string as code.
- `BB.Web/ResultHttpExtensions.ToProblem()`: 503 / 404 / 409 / 422 / 400, `codes` and field `errors`. Good base.
- `BB.Observability/Errors/PlatformExceptionHandler`: `500` with `errorId` + `traceId` and no code; EF concurrency →
  `409 Concurrency.Conflict`; unique index → `409 Conflict.Duplicate`. `UseStatusCodePages()` plus
  `CustomizeProblemDetails` already give a body to empty 401/403/404 answers, but with no code.
- `BB.Grpc`: `ServerExceptionInterceptor` (Internal + `error-id` trailer), `ValidationInterceptor`
  (`INVALID_ARGUMENT` + `google.rpc.BadRequest`). No `ErrorInfo`, no business-error convention.
- About **119** distinct codes in 15 `*Errors.cs` files plus constants, in three styles: `Customer.Email.Taken`
  (Sales, Inventory, Identity, Workflow, Integration), `role.name_required` (AuthZ), `jobs.run.not-retryable` /
  `idempotency.in-progress` (BB.Jobs, BB.Web). Some have no aggregate (`Email.Required` in Sales' `Email` value
  object); some names exist in more than one service with no owner prefix (`*.NotFound`, `Policy.OutOfRange`).
- Problems built by hand without a code: `BB.Web` idempotency 400s, Integration `Preconditions` (400/412/428), Web.Bff
  `AuthEndpoints` (400/401/503), Identity `AccountEndpoints` (401), `BB.Jobs` management endpoints, Workflow's 403,
  Integration's partner query and webhook endpoints (400/401/403/413/414/422/429/503), Web.Bff jobs overview and
  client-errors endpoints.
- Frontend: `shared/api/problemDetails.ts` (`ApiError`, `fieldErrorsFor(error, known: ErrorCodeMap)`), and
  hand-written code → field → i18n key maps per feature (`roles/schema.ts`, `users/schema.ts`, `CustomersPage.tsx`),
  plus `CONCURRENCY_CONFLICT_CODE` / `IDEMPOTENCY_IN_PROGRESS_CODE` constants. A typo there fails silently.
- Integration: `CallOutcome` (Success, Rejected, Invalid, Disabled, NotConfigured, Unavailable, Timeout, Forbidden) and
  the vendor's `RejectionCode` passed through as is.

## 3. The error code

### 3.1 Shape

```
BUS-SAL-0003
│   │   └── number: allocated by the tool, per owner and category, never reused
│   └────── owner: the registered 3-letter code of the service or building block (§3.3)
└────────── category: VAL | BUS | SEC | INT | SYS (§3.2)
```

Each code has a readable **name** in its owner's catalog (`Customer.Email.Taken`), unique within the owner. Code and
name are bound forever: renaming the name is allowed (it is only a developer label), changing what a code means is not;
a new meaning gets a new code and the old one is retired.

### 3.2 Categories

| Category | Meaning | What the user can do | Allowed kinds (§5) |
|---|---|---|---|
| `VAL` | The input is wrong: missing, too long, bad format, out of range. Usually tied to a field. | Correct the input | `Validation` |
| `BUS` | The input is well formed but a business rule refuses it: not found, already used, wrong state, not allowed for this record, refused on its merits. | Follow the rule, pick another record | `NotFound`, `Conflict`, `Forbidden`, `Unprocessable` |
| `SEC` | Authentication and authorization: not signed in, session ended, no permission, locked account, too many attempts. | Sign in, ask for access, wait | `Unauthenticated`, `Forbidden`, `TooManyRequests` |
| `INT` | A dependency or third party: unavailable, timed out, circuit open, refused by the partner, partner not configured. | Try later; or the partner refused (message says why) | `Unavailable`, `Unprocessable`, `Conflict` |
| `SYS` | System and protocol: unexpected failure, stale version, idempotency key reuse or in progress, missing/invalid precondition header, payload or URI too large, malformed request, rate limit. | Reload / retry; for `Unexpected`, give the error id to support | `Validation`, `Conflict`, `Unprocessable`, `PreconditionFailed`, `PreconditionRequired`, `PayloadTooLarge`, `UriTooLong`, `TooManyRequests`, `Unexpected`, `NotFound` |

`SYS` + `Validation` is only for protocol input (a malformed JSON body, a bad `Idempotency-Key` or `If-Match` header),
never for a business field. `SYS` + `NotFound` is only for "no such route". `SYS` + `Unprocessable` is only for an
`Idempotency-Key` reused with a different request (added in E1: that answer is `422` today, as the IETF
Idempotency-Key draft says).

### 3.3 Owner registry

| Code | Owner | Catalog file |
|---|---|---|
| `PLT` | Platform building blocks (`BB.Domain`, `BB.Web`, `BB.Observability`, `BB.Grpc`, `BB.Messaging`, `BB.Security`) | `backend/BuildingBlocks/BB.Domain/Errors/error-catalog.json` |
| `JOB` | `BB.Jobs` (job management API in every worker) | `backend/BuildingBlocks/BB.Jobs/Errors/error-catalog.json` |
| `BFF` | `Web.Bff` | `backend/BFF/Web.Bff/Errors/error-catalog.json` |
| `SAL` | Sales | `backend/Services/Sales/src/Sales.Domain/Errors/error-catalog.json` |
| `INV` | Inventory | `backend/Services/Inventory/src/Inventory.Domain/Errors/error-catalog.json` |
| `IDN` | Identity | `backend/Platform/Identity/src/Identity.Domain/Errors/error-catalog.json` |
| `AZN` | Authorization | `backend/Platform/Authorization/src/AuthZ.Domain/Errors/error-catalog.json` |
| `AUD` | Audit | `backend/Platform/Audit/src/Audit.Domain/Errors/error-catalog.json` (fixed in E1: `Audit.Domain` exists; `AuditErrors` sits in `Audit.Application` today) |
| `NTF` | Notification | `backend/Platform/Notification/src/Notification.Api/Errors/error-catalog.json` (only if it has codes) |
| `WFL` | Workflow | `backend/Platform/Workflow/src/Workflow.Domain/Errors/error-catalog.json` |
| `ITG` | Integration (management API, gateway, invocation) | `backend/Platform/Integration/src/Integration.Domain/Errors/error-catalog.json` |

`ITG`, not `INT`, so the owner is never confused with the `INT` category. The exact folders are fixed in E1 / E2
(the project that already holds the owner's `*Errors` classes); the registry table moves to the Constitution in E1.

### 3.4 Examples (final numbers are allocated by the tool in E2 / E3)

| Today | New code | Name | Kind |
|---|---|---|---|
| `Customer.Name.Required` | `VAL-SAL-0001` | `Customer.Name.Required` | Validation |
| `Customer.Email.Taken` | `BUS-SAL-0001` | `Customer.Email.Taken` | Conflict |
| `Customer.TaxNumber.Rejected` | `INT-SAL-0001` | `Customer.TaxNumber.Rejected` | Unprocessable |
| `Customer.TaxNumber.VerificationUnavailable` | `INT-SAL-0002` | `Customer.TaxNumber.VerificationUnavailable` | Unavailable |
| `role.name_already_used` | `BUS-AZN-0001` | `Role.Name.Taken` | Conflict |
| `Workflow.Action.NotPermitted` | `BUS-WFL-00nn` | `Action.NotPermitted` | **Forbidden** |
| `Concurrency.Conflict` | `SYS-PLT-0002` | `Concurrency.Conflict` | Conflict |
| `idempotency.in-progress` | `SYS-PLT-0004` | `Idempotency.InProgress` | Conflict |
| (500, no code) | `SYS-PLT-0001` | `Unexpected` | Unexpected |
| (401, no code) | `SEC-PLT-0001` | `Authentication.Required` | Unauthenticated |
| (403, no code) | `SEC-PLT-0002` | `Permission.Denied` | Forbidden |

## 4. The catalog and the tool

### 4.1 Catalog file

```json
{
  "owner": "SAL",
  "ownerName": "Sales",
  "namespace": "Sales.Domain.Errors",
  "className": "SalesErrorCodes",
  "codes": [
    {
      "code": "BUS-SAL-0001",
      "name": "Customer.Email.Taken",
      "kind": "Conflict",
      "field": "Email",
      "message": {
        "en": "Another customer already uses this email.",
        "ar": "يوجد عميل آخر يستخدم هذا البريد الإلكتروني."
      },
      "state": "active"
    },
    {
      "code": "VAL-SAL-0002",
      "name": "Customer.Name.TooLong",
      "kind": "Validation",
      "field": "Name",
      "message": { "en": "Name can be at most {max} characters.", "ar": "يمكن أن يكون الاسم {max} حرفًا على الأكثر." },
      "params": [ "max" ],
      "state": "active"
    }
  ]
}
```

- `state`: `active` or `retired` (a retired code keeps its entry, its number is never given again).
- `field`: the default request property (PascalCase, as today); a definition may be used with another field.
- `params`: the placeholder names its messages use; both messages use exactly these.
- Messages are for the end user: short, polite, say what to do; never a stack trace, a type name, a SQL text or
  personal data.

### 4.2 Generated files (never edited by hand)

| File | Contents |
|---|---|
| `<catalog folder>/<ClassName>.g.cs` | `public static partial class SalesErrorCodes` with nested static classes by name segments: `SalesErrorCodes.Customer.Email.Taken` is an `ErrorCode` (code, name, kind, default field, English message template, param names) |
| `frontend/src/shared/api/generated/errors/errorCodes.ts` | `export const ErrorCodes = { Sales: { Customer: { Email: { Taken: 'BUS-SAL-0001' } } }, ... } as const` and the `ErrorCode` union type |
| `frontend/src/shared/api/generated/errors/messages.en.json`, `messages.ar.json` | code → message template, loaded as the i18n namespace `errors` |
| `docs/reference/ERROR-CATALOG.md` | every code of every owner: code, name, kind, HTTP status, field, English and Arabic message, state |

### 4.3 Tool commands

```bash
# allocate the next number and add an entry, then regenerate everything
dotnet run --project backend/Tools/ErrorCatalog -- add --owner SAL --category BUS --name Customer.Email.Taken \
  --kind Conflict --field Email --en "Another customer already uses this email." --ar "يوجد عميل آخر يستخدم هذا البريد الإلكتروني."
dotnet run --project backend/Tools/ErrorCatalog -- retire --code BUS-SAL-0001
dotnet run --project backend/Tools/ErrorCatalog -- generate      # all catalogs → all generated files
dotnet run --project backend/Tools/ErrorCatalog -- check         # what the tests check, for CI and pre-commit
# a new owner (already in the registry and Constitution 5.3) gets its empty catalog (added in E1)
dotnet run --project backend/Tools/ErrorCatalog -- init --owner SAL --owner-name Sales \
  --catalog Services/Sales/src/Sales.Domain/Errors/error-catalog.json --namespace Sales.Domain.Errors --class SalesErrorCodes
```

The tool finds catalogs by the registry (a list of catalog paths in one file, `backend/error-catalogs.json`), never by
scanning the disk, so a misplaced catalog is an error, not a silent skip.

### 4.4 `ErrorCode` and `Error` in `BB.Domain`

```csharp
// Generated: one per catalog entry.
public static readonly ErrorCode Taken = new("BUS-SAL-0001", "Customer.Email.Taken", ErrorKind.Conflict, "Email",
    "Another customer already uses this email.");

// Hand-written domain errors keep their place and their API, now built from definitions:
public static class CustomerErrors
{
    public static readonly Error EmailTaken = SalesErrorCodes.Customer.Email.Taken.ToError();
    public static Error NameTooLong(int max) => SalesErrorCodes.Customer.Name.TooLong.ToError(("max", max));
    public static Error NotFound(CustomerId id) => SalesErrorCodes.Customer.NotFound.ToError();  // no id in the text
}
```

- `ErrorCode.ToError(field?: ..., params...)` fills the English message from the template; `Error` carries `Code`,
  `Name`, `Kind`, `Field`, `Message`, `Params`, `ErrorId`.
- `ErrorType` is renamed `ErrorKind` (or kept and extended; decided in E1 by the smaller diff) and gains the kinds of D9.
- The string factories stay during E1–E3 so the build is green at every commit, then are removed in E3.

## 5. Error kinds and HTTP status codes

The one table (moves to Constitution Article 5 and 02-BACKEND §4 in E1):

| Kind | HTTP | Produced by | Notes |
|---|---|---|---|
| `Validation` | 400 | use cases (`VAL`), pipeline (`SYS`: malformed body, bad header) | field errors in `errors` |
| `Unauthenticated` | 401 | pipeline only (JWT, session, sign-in) | `WWW-Authenticate` as today |
| `Forbidden` | 403 | pipeline (`SEC`), use cases (`BUS`: "not allowed for this record") | |
| `NotFound` | 404 | use cases (`BUS`), pipeline (`SYS`: no route) | |
| `Conflict` | 409 | use cases (`BUS`), pipeline (`SYS`: concurrency, duplicate key, idempotency) | |
| `PreconditionFailed` | 412 | pipeline only (Integration's `If-Match`) | |
| `PayloadTooLarge` | 413 | pipeline only | |
| `UriTooLong` | 414 | pipeline only (partner gateway) | |
| `Unprocessable` | 422 | use cases (`BUS`, `INT`: refused on its merits, often by a third party) | |
| `PreconditionRequired` | 428 | pipeline only | |
| `TooManyRequests` | 429 | pipeline only (rate limiters) | `Retry-After` |
| `Unexpected` | 500 | exception handlers only | `errorId` |
| `Unavailable` | 503 | use cases (`INT`), pipeline (`SYS`: e.g. permissions still loading) | `errorId` when one was logged; `Retry-After` when known |

When a result holds several errors, the status is the most severe in this order: `Unexpected` > `Unavailable` >
`Forbidden` > `NotFound` > `Conflict` > `Unprocessable` > `Validation` (today's order, with `Forbidden` added). No
other status is used for a failure; `502`/`504` are not used (a timeout of a dependency is `Unavailable`).

## 6. The Problem Details answer

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "Another customer already uses this email.",
  "codes": [ "BUS-SAL-0001" ],
  "details": [ { "code": "BUS-SAL-0001", "field": "Email" } ],
  "errors": { "Email": [ "Another customer already uses this email." ] },
  "traceId": "00-…",
  "errorId": "K7Q2-9MZX"
}
```

| Member | Always | Meaning |
|---|---|---|
| `type`, `title`, `status` | yes | the status's standard `type` link and title (one fixed title per status, in `BB.Web`) |
| `detail` | yes | English, safe text: the first error's message; for `500` the fixed "An unexpected error occurred." |
| `codes` | yes | every code of the answer, at least one (kept for compatibility with the current client) |
| `details` | yes | one entry per error: `code`, `field` (when tied to an input), `params` (placeholder values; `vendorCode` for a partner refusal) |
| `errors` | for field errors | ASP.NET `ValidationProblemDetails` shape (field → English messages), as today |
| `traceId` | yes | as today (`BB.Observability`) |
| `errorId` | `500`, and `503` when logged | the support reference (07 §3) |

Partner-facing answers on `Integration.Gateway` keep Constitution 6.1: the same shape, one generic `SEC-ITG` / `VAL-ITG`
code per status, no internal reason in `detail`.

## 7. Exception handling at every boundary

| Boundary | One handler (building block) | Unexpected exception → | Rules |
|---|---|---|---|
| HTTP (every API, worker, Web.Bff, gateway) | `BB.Observability` `PlatformExceptionHandler` + status-code pages | `500` `SYS-PLT-0001` + `errorId`; EF concurrency → `409 SYS-PLT` concurrency code; unique index → `409 SYS-PLT` duplicate code; malformed JSON / binding → `400 SYS-PLT`; request too large → `413 SYS-PLT` | client cancel → 499, not an error (as today) |
| gRPC server | `BB.Grpc` `ServerExceptionInterceptor` | `INTERNAL` + `error-id` trailer + `ErrorInfo(reason = SYS-PLT-0001)` | a handler's failed `Result` → `ToRpcStatus()`: `ErrorInfo` per code, `BadRequest` for fields, gRPC code from the kind (`INVALID_ARGUMENT`, `NOT_FOUND`, `ALREADY_EXISTS`/`ABORTED`, `PERMISSION_DENIED`, `FAILED_PRECONDITION`, `UNAVAILABLE`) |
| gRPC client | `BB.Grpc` client interceptors | `RpcException` → `Error` with the server's code (from `ErrorInfo`), or `INT-PLT` "dependency unavailable" (with the logged `errorId`) for `UNAVAILABLE` / `DEADLINE_EXCEEDED` / circuit open | the caller handles a `Result`, never an `RpcException` |
| Kafka consumer | `BB.Messaging` `KafkaInboxConsumer` | retried as today, then to `.dlq` with headers `error.code`, `error.id`, `error.kind` (`transient` / `permanent`) | a handler returns a failed `Result` for a permanent business refusal: logged with its code, sent to `.dlq` without retries |
| Background job run | `BB.Jobs` dispatcher | run `Failed` with `errorId` and `SYS-PLT-0001`, safe message as today | a job returning a failed `Result` records the code on the run |
| Outbound integration call | Integration `SyncInvoker` / `AsyncInvoker` | outcome `Unavailable` + `errorId` | every `CallOutcome` maps to one `INT-ITG` code (§8) |

General rules (Constitution Article 5 in E1):

- Never throw for an expected outcome; return a `Result` (5.1, unchanged).
- Never catch `Exception` (or a base type) in a service to hide it. A `catch` in a service is allowed only for a
  **specific** exception that the code turns into a defined `Error` (for example a driver's timeout into
  `INT-…` `Unavailable`), and it logs it once with an error id. Catch-all handlers exist only in the building blocks
  above.
- No service defines its own exception types for business outcomes.
- An exception message never reaches a client, a partner, a Kafka header or a job's visible message.
- Every unexpected failure is logged **once**, where it is turned into a standard failure, with its error id (07).

## 8. Integration and third-party codes

| `CallOutcome` | Code (name) | Kind |
|---|---|---|
| `Rejected` | `INT-ITG-…` `Call.Rejected` (`params.vendorCode`, vendor message only as English `detail` if the connector marks it safe) | Unprocessable |
| `Invalid` | `VAL-ITG-…` `Call.Invalid` | Validation |
| `Disabled` | `INT-ITG-…` `Call.Disabled` | Unavailable |
| `NotConfigured` | `INT-ITG-…` `Call.NotConfigured` | Unavailable |
| `Unavailable` | `INT-ITG-…` `Call.Unavailable` (+ `errorId`) | Unavailable |
| `Timeout` | `INT-ITG-…` `Call.Timeout` (+ `errorId`) | Unavailable |
| `Forbidden` | `SEC-ITG-…` `Call.Forbidden` | Forbidden |

A business service that calls a capability turns these into **its own** codes where its user needs a specific message
(today Sales: `Customer.TaxNumber.Rejected` / `VerificationUnavailable` / `VerificationTimedOut`), and otherwise passes
the `INT-ITG` error on. `vendorCode` is kept for support and logs, never shown as the message.

## 9. Frontend

- Generated `ErrorCodes` constants and `errors` i18n namespace (§4.2), registered once in `shared/i18n`.
- `shared/api/problemDetails.ts` reads `details`: `fieldErrorsFor(error)` needs no map any more; each `details` entry
  with a `field` gives the camelCase form field the translated message `t('errors:<code>', params)`; entries without
  a field are the form's general error. Unknown code (newer backend) → the English `detail`.
- One shared presenter for non-form failures (toast / alert): message by code, else by status; shows the code, and the
  `errorId` for `500` / `503` ("give this reference to support").
- `isConcurrencyConflict` / idempotency helpers use `ErrorCodes.Platform…` constants instead of strings.
- Per-feature `ErrorCodeMap` maps are removed (roles, users, customers); the messages they pointed at move to the
  catalogs' Arabic and English texts.
- Tests: the shared mapping, one test per migrated screen that a server code shows the Arabic and English message
  under the right field.

## 10. Observability

- The request log line of a failed answer carries `error.code` (the first code) and `error.codes` when there are more
  (07 §2 fields). 4xx are still not `Error` logs (07 §2 rule unchanged).
- Metric `company.http.server.failures` (counter; tags `error.code`, `http.response.status_code`, `service`) on the
  `Company.Web` meter, or the existing request metric gets an `error.code` tag, whichever 07 §5 allows with less
  cardinality risk (decided in E5). Documented in `docs/reference/METRICS.md`. *Decided in E5:* a counter of its own on
  the meter `Company.Http` in `BB.Observability` (see its As built note).
- `ERROR-CATALOG.md` is the support page: code → owner, meaning, what the user was told.

## 11. Rules and enforcement

Constitution Article 5 is rewritten in E1 to say D1–D13 briefly, with the owner registry and the kind/status table.
New or extended tests (in `Solution.ArchitectureTests` unless said otherwise):

| Test | Fails when |
|---|---|
| `ErrorCatalogTests.Catalogs_are_valid` | bad code format, unknown category or owner, category/kind not allowed (§3.2), duplicate code or name, number reused, missing English or Arabic message, placeholders differ between languages or from `params` |
| `ErrorCatalogTests.Generated_files_are_current` | any generated C#, TS, JSON or `ERROR-CATALOG.md` differs from what the tool would write now |
| `ErrorCatalogTests.Every_catalog_is_registered` | a `error-catalog.json` exists that `backend/error-catalogs.json` does not list, or the reverse |
| `ErrorRulesTests.Errors_come_only_from_catalog_definitions` | `new Error(` or an `Error.*("…")` string factory outside `BB.Domain` (after E3: the factories no longer exist) |
| `ErrorRulesTests.No_hand_made_problem_answers` | `Results.Problem`, `TypedResults.Problem`, `new ProblemDetails`, `StatusCodes.Status4xx/5xx` in a non-2xx answer outside `BB.Web` / `BB.Observability` (small allowlist with reasons, e.g. MockPartner) |
| `ErrorRulesTests.No_catch_all_in_services` | `catch (Exception` / `catch {` in a service project outside an allowlist with a reason per entry |
| `ObservabilityRulesTests` (existing) | a host sets up its own problem details or exception handler (unchanged) |
| Integration tests in `BB.Web.Tests` / `BB.Observability.Tests` | a status without a code, a 500 without `errorId`, the shape of §6 not met |
| Frontend `problemDetails.test.ts` | the generic mapping, unknown codes, params |

## 12. Migration of the existing codes

- Every current code gets a catalog entry through the tool (category from its meaning, kind from today's `ErrorType`
  except the `Forbidden` corrections), and its call sites use the generated definition.
- Tests that assert a code string switch to the generated constant (`SalesErrorCodes.Customer.Email.Taken.Code`),
  never to a new literal.
- OpenAPI descriptions that name codes (for example `CustomerEndpoints` "code Customer.TaxNumber.Rejected") name the
  new code and the name.
- The frontend's maps and literals switch in the phase that changes their backend codes, so every commit is green.
- No code is persisted in our databases today except vendor `RejectionCode` (unchanged) and Workflow's process error
  codes (out of scope, D18); E2 confirms this before renaming.

## 13. Phases and deliverables

One phase = one or more green commits and an **As built** note here. Each phase runs in its own session, in order.
Every phase ends with `dotnet build Company.sln`, `dotnet test Company.sln` and (when the frontend changed)
`npm run typecheck && npm run lint && npm test && npm run build`, results reported in its As built note.

### Phase E0: This plan

Deliverables: this document. Done when committed on `feature/error-handling`.

### Phase E1: Rules, `BB.Domain` model, the catalog tool, the platform catalog

- Constitution Article 5 rewritten (§11), owner registry, kind/status table; 02-BACKEND §4 errors section updated;
  `docs/README.md` / `docs/reference/` entry for `ERROR-CATALOG.md`.
- `BB.Domain`: `ErrorKind` (or extended `ErrorType`), `ErrorCode`, `Error` with `Name`, `Params`; string factories kept
  for now.
- `backend/Tools/ErrorCatalog` (add, retire, generate, check), `backend/error-catalogs.json`, the C# / TS / JSON / MD
  generators, its own tests.
- `PLT` catalog with the platform codes (unexpected, concurrency conflict, version required, duplicate, idempotency
  key required/invalid/reused/in progress, authentication required, permission denied, malformed request, no route,
  payload too large, too many requests, dependency unavailable, precondition required/failed/invalid).
- `ErrorCatalogTests` (valid, current, registered).
- Done when: the tool generates every file, tests pass, no behaviour changed yet.

**As built (E1)**

- **Rules.** Constitution Article 5 rewritten (5.1–5.7): code format, the category table with allowed kinds, the owner
  registry, catalog + tool as the only source, the kind → HTTP table and severity order, the Problem Details shape
  (with a *Rolling out* note naming phases E2–E4 as the evidence for today's gaps), exception handling at boundaries,
  the enforcing tests. 02-BACKEND §4 errors (the `CustomerErrors` example in the target shape, marked as such), the
  naming table and the `Errors/` folder; 10 §3 / §6; knowledge-base README §4; `AGENTS.md` short form;
  `docs/README.md` lists `docs/reference/ERROR-CATALOG.md`.
- **`BB.Domain`.** `ErrorType` **kept and extended** (not renamed `ErrorKind`): the rename would have touched about 16
  files and every `.Type` use for no runtime gain. New values are appended (`Forbidden`, `Unauthenticated`,
  `PreconditionFailed`, `PreconditionRequired`, `PayloadTooLarge`, `UriTooLong`, `TooManyRequests`, `Unexpected`), so
  existing numeric values are unchanged. "Kind" in this plan means `ErrorType`; `ErrorCode.Kind` is typed `ErrorType`.
  `ErrorCode` (`Code`, `Name`, `Kind`, `Field`, `Message` template, `Parameters`) with `ToError(params)` and
  `ToError(field, params)`: fills `{name}` placeholders with invariant-culture values, refuses a missing, unknown or
  repeated placeholder. `Error` gains `Name` and `Params` (ordered as the catalog lists them) and compares `Params` by
  content. The string factories are unchanged; `ToProblem()` is unchanged (any new kind would give `400` until E2; no
  call site produces one).
- **Tool** `backend/Tools/ErrorCatalog` (in `Company.sln` under `Tools`, System.Text.Json + a reference to `BB.Domain`
  for the kind names): `add`, `retire`, `generate`, `check`, plus **`init`** (a new owner's empty catalog and its
  registry path; needed because `add` must not guess a namespace, class and folder). Every changing command validates
  the whole workspace first and writes nothing when it is invalid; unknown options are refused before anything is
  written. The registry `backend/error-catalogs.json` lists **every** owner of Constitution 5.3 (code, description) and,
  once it exists, its catalog path; the tool finds catalogs only through it. Generated: `<ClassName>.g.cs` next to the
  catalog (nested static classes by name segment, `global::`-qualified types, `<auto-generated>` header),
  `errorCodes.ts` (`ErrorCodes.<OwnerName>.<Name…>` `as const`, and the `ErrorCode` union), `messages.en.json` /
  `messages.ar.json` (code → message, i18next `{{name}}` placeholders; no header, JSON has no comments) and
  `docs/reference/ERROR-CATALOG.md` (legend from the tool's category and kind tables, then one table per owner, owners
  without a catalog say so). Output is sorted (codes ordinal, names by segment), LF, UTF-8 without BOM; `check`
  compares with line ends normalised, so a CRLF checkout (`core.autocrlf=true`) is current. **Retired** codes are left
  out of the C# and TypeScript definitions (they can no longer be produced) and kept in the message bundles and the
  reference page (an older pod may still answer with one during a rolling upgrade).
- **Validation** (`Validator`): code regex and owner part, category/kind table, known kind (exact enum name), name
  PascalCase segments, no name that is also the start of another, no segment repeating its parent and no first segment
  equal to the class or owner name (C# would not compile), `field` PascalCase, state, both messages present, trimmed and
  one line, the Arabic one with Arabic letters, placeholders `{camelCase}` equal in both languages and to `params`, no
  stray brace, unique code and name, unique owner name and class across catalogs; registry: 3-letter owner codes that
  are not a category, no duplicate owner or path, relative forward-slash paths named `error-catalog.json`. "Number
  reused" is checked as **no gap** in an owner's numbers per category (a gap is a deleted code whose number could come
  back); deleting the highest number cannot be detected from the file and is left to review.
- **`PLT` catalog** created with `init` and filled only with `add` (numbers allocated by the tool, in this order):
  `SYS-PLT-0001` `Unexpected` (Unexpected), `0002` `Concurrency.Conflict` (Conflict), `0003`
  `Concurrency.VersionRequired` (Validation, field `Version`), `0004` `Idempotency.InProgress` (Conflict), `0005`
  `Idempotency.KeyRequired` (Validation), `0006` `Idempotency.KeyInvalid` (Validation), `0007` `Idempotency.KeyReused`
  (**Unprocessable**, see below), `0008` `Record.Duplicate` (Conflict; today `Conflict.Duplicate`), `0009`
  `Request.Malformed` (Validation), `0010` `Route.NotFound` (NotFound), `0011` `Request.PayloadTooLarge`
  (PayloadTooLarge), `0012` `RateLimit.Exceeded` (TooManyRequests), `0013` `Precondition.Required`
  (PreconditionRequired), `0014` `Precondition.Failed` (PreconditionFailed), `0015` `Precondition.Invalid`
  (Validation); `SEC-PLT-0001` `Authentication.Required` (Unauthenticated), `SEC-PLT-0002` `Permission.Denied`
  (Forbidden); `INT-PLT-0001` `Dependency.Unavailable` (Unavailable). No `UriTooLong` code: only the partner gateway
  answers `414`, and that is `ITG`'s (E4). No call site uses them yet (E2).
- **Deviation: `SYS` allows `Unprocessable`.** §3.2 listed "idempotency key reuse" under `SYS` but not the kind its
  answer has today (`422`, `IdempotencyProblems.KeyReused`, as the IETF Idempotency-Key draft says). Making it
  `Conflict` would change a status the SPA and the draft rely on; the closest option consistent with the plan was to
  allow `SYS` + `Unprocessable` for that case only (§3.2, Constitution 5.2 and 5.5, the tool's `Rules`).
- **Tests.** `backend/Tests/ErrorCatalog.Tests` (in `Company.sln` under `Tests`): commands (`init`, numbering per
  category, a retired number never given again, refusal writes nothing, params from placeholders, unknown option,
  `check` with CRLF and with a stale or missing file, idempotent `generate`), every validation rule, generator shapes
  and determinism, and `ErrorCodeTests` for the `BB.Domain` model (BB.Domain has no test project of its own).
  `Solution.ArchitectureTests/ErrorCatalogTests`: `Catalogs_are_valid`, `Generated_files_are_current`,
  `Every_catalog_is_registered` (every `error-catalog.json` under `backend/`, skipping `bin`/`obj`, against the
  registry) and `Owner_registry_matches_the_constitution` (the 5.3 table and the registry list the same owners, and a
  registered catalog path equals the Constitution's).
- **Frontend.** `src/shared/api/generated/errors/` is ignored by ESLint like the rest of `generated/` and is
  type-checked by `tsc -b`; nothing imports it yet (E2 / E6).
- **Gates** (2026-12-12). The developer's local stack was running from the in-tree `bin/Debug` folders and locked
  them, so the backend ran with `--artifacts-path` outside the tree and `COMPANY_BACKEND_ROOT=backend`:
  `dotnet build Company.sln` 0 warnings, 0 errors; `dotnet test Company.sln` every project passed (`ErrorCatalog.Tests`
  55, `Solution.ArchitectureTests` 197) except `Workflow.IntegrationTests.OpenApiFileTests.The_file_says_what_the_service_answers`,
  which finds `Company.sln` only above its own binaries (it ignores `COMPANY_BACKEND_ROOT`), so it cannot run from an
  out-of-tree artifacts path; rerun with artifacts under `backend/bin/` it passed. Frontend: `npm run typecheck`,
  `npm run lint`, `npm test` (40 files, 296 tests) and `npm run build` pass. A first full `npm test` run, made while the
  backend tests loaded the machine, timed out once in `integrations/features/connection/connection.test.tsx` (5 s
  limit); that file passed alone (9/9) and the full rerun passed.

### Phase E2: HTTP answer standard in `BB.Web` / `BB.Observability`

- `ToProblem()` builds §6 (`details`, `params`, status order with `Forbidden`), one title per status.
- `PlatformProblems` factory in `BB.Web` for pipeline answers (idempotency, preconditions, rate limits, auth) using
  `PLT` codes; `PlatformExceptionHandler` and status-code pages add the `PLT` code to 500/401/403/404/413/429 and
  malformed-body 400s.
- Building-block call sites switched: idempotency filter, concurrency (`BB.Domain.Concurrency`), duplicate key.
- Frontend `problemDetails.ts` reads `details` and keeps reading the old members (so the SPA works during E3–E5);
  constants for the platform codes from the generated file; tests.
- Done when: every answer produced by a building block has a code and the §6 shape; BB tests and frontend tests pass.

**As built (E2)**

- **Where the shape lives.** The kind → status table, the severity order, one fixed `type` / `title` per status and
  the §6 builder are `BB.Observability.Errors.ErrorProblems`, not `BB.Web` (§14 asked for `BB.Web`): the exception
  handler and the status-code pages build the same answer, and Web.Bff, Integration.Gateway and Notification.Api use
  `BB.Observability` without `BB.Web`. `BB.Observability` now references `BB.Domain` (which references nothing);
  `BB.Web` references `BB.Observability` (every project that uses `BB.Web` already did). Putting the shape in `BB.Web`
  instead would have pulled `BB.Web` into `BB.Messaging` and the Infrastructure projects through `BB.Observability`.
  `BB.Web`'s `ToProblem()` is a one-liner over it, plus `ErrorType.HttpStatusOf()`.
- **The table** has a row for every `ErrorType`; `Solution.ArchitectureTests/ErrorCatalogTests.The_runtime_status_table_is_the_tool_table`
  proves it equals `ErrorCatalog.Rules.HttpStatus`. **Severity** (all kinds, not only the seven of §5):
  `Unexpected` > `Unavailable` > `Unauthenticated` > `Forbidden` > `TooManyRequests` > `PayloadTooLarge` > `UriTooLong`
  > `NotFound` > `PreconditionRequired` > `PreconditionFailed` > `Conflict` > `Unprocessable` > `Validation` (§5's order
  kept; the pipeline-only kinds sit where their check runs).
- **The answer** (`ErrorProblems.Create`): `type` / `title` are the RFC 9110 / 6585 reason phrases ("Bad Request",
  "Conflict", "Unprocessable Content", "Internal Server Error" …; they equal ASP.NET Core's defaults where those exist,
  so the status-code pages' titles are the same); `detail` is the first message of the deciding kind (`500`: the fixed
  "An unexpected error occurred."); `codes` (distinct) and `details` (`code`, `field` when set, `params` when any;
  `ErrorDetail` record, camelCase members). The form answers (`400`, `409`, `422`) keep **every** error and the
  field messages in `errors` (an error without a field under `""`, the form's general message, as today); the other
  statuses keep only the errors of the deciding kind and no `errors`. A `503` carries the `errorId` of its error.
- **Every answer has a code.** `CustomizeProblemDetails` (`ErrorProblems.Complete`) gives an answer without `codes`
  the platform code of its status: 400/411/415 `SYS-PLT-0009`, 401 `SEC-PLT-0001`, 403 `SEC-PLT-0002`, 404 and 405
  `SYS-PLT-0010`, 412 `SYS-PLT-0014`, 413/431 `SYS-PLT-0011`, 428 `SYS-PLT-0013`, 429 `SYS-PLT-0012`, 500/501
  `SYS-PLT-0001`, 502/503/504 `INT-PLT-0001`; with that code's message as `detail` when it has none. 409 and 422 have
  no fallback (only a catalog error can say what conflicted). An answer with `codes` but no `details` gets one entry per
  code. Titles and codes an answer already has are kept, so services' hand-made problems keep their texts until E3/E4.
  This covers the pipeline's empty 401 (JWT challenge), 403 (authorization), 404 (no route; also `GrpcPortGuard`), 405,
  429 (rate limiters) answered by the status-code pages. `405` and `415` are framework statuses outside §5's table; they
  keep their status (changing it would break HTTP semantics) and get the closest platform code.
- **`PlatformExceptionHandler`**: EF concurrency → `409 SYS-PLT-0002`, ORA-00001 → `409 SYS-PLT-0008` (its catalog text
  replaces "Another change saved the same value first …"), both from the definitions; **new:**
  `BadHttpRequestException` (malformed JSON, a value that does not bind, a body over Kestrel's limit) → its own status
  with `400 SYS-PLT-0009` / `413 SYS-PLT-0011`, logged at `Information`, no error id. Before, in Development (where
  minimal APIs throw on bad requests) such a request was a `500` with an `Error` log. Unexpected → `500 SYS-PLT-0001`
  with `errorId`, title "Internal Server Error" (was "An unexpected error occurred.", now the `detail`).
- **`PlatformProblems`** (`BB.Web`): `Of(Error)`, `Of(ErrorCode)`, `IdempotencyKeyRequired/KeyInvalid/KeyReused/InProgress`
  (with `Retry-After`, `IdempotencyRetryAfterSeconds`), `PreconditionRequired/Failed/Invalid`, `TooManyRequests` (with
  `Retry-After` rounded up), `AuthenticationRequired`, `PermissionDenied`. `IdempotencyProblems` and its string codes
  are removed; the idempotency filter and `BB.Jobs`' submission answers use `PlatformProblems`; the filter's OpenAPI
  text names `SYS-PLT-0004` / `SYS-PLT-0007` (Workflow's checked-in `docs/api/openapi.json` updated to match).
  Integration's `Preconditions` and the Web.Bff / gateway rate limiters switch to it in E3/E4 as planned.
- **`BB.Domain.Concurrency`**: `Conflict` = `SYS-PLT-0002`, a missing version = `SYS-PLT-0003` on field **`Version`**
  (the §14 question: the catalog default kept; the SPA lower-cases the first letter of every `errors` key, so it still
  reads `version`). The string constants `ConflictCode` / `VersionRequiredCode` are removed; their users read the
  definitions: Integration `Preconditions` (still `412` with `SYS-PLT-0002` until E4), Workflow `CaseRunner` (the
  step-visit check keeps its own message with `SYS-PLT-0003` until E4 gives it a `WFL` code), an Inventory test.
- **Persisted codes** (§12 asked E2 to confirm): besides Integration's vendor `RejectionCode` and Workflow's process
  codes (D18), `BB.Jobs`' `JOB_SUBMISSIONS.RESULT_CODE` (`jobs.*` codes, `VARCHAR2(100)`; E3 must decide what old
  rows show) and the idempotency store's replayed bodies (24 h, whatever code the first answer had). Nothing else.
- **Frontend.** `problemDetails.ts`: `ProblemDetailEntry`, `details` on `ProblemDetails`, `problemCodes(problem)` and
  `ApiError.codes` / `ApiError.details` (codes from `codes` **and** `details`, so a screen works with either member);
  `isConcurrencyConflict`, `isIdempotencyInProgress` and `fieldErrorsFor` read through them;
  `CONCURRENCY_CONFLICT_CODE` / `IDEMPOTENCY_IN_PROGRESS_CODE` are the generated `ErrorCodes.Platform…` constants.
  `errors` and `codes` are still read (E6 removes them). New `problemDetails.test.ts`; `warehouses.test.tsx` uses the
  generated constant; comments that named the old codes updated.
- **Rules and docs.** Constitution 5.6 (where the shape lives, the fallback code, rolling-out note now E3–E4), 7.2
  (`409 SYS-PLT-0002`, `400 SYS-PLT-0003`), 5.7 enforcement list; 02 §4 (every kind mapped) and §8 (concurrency,
  duplicate and idempotency codes); 06 §forms (codes from `codes` and `details`, generated constants); 10 (the
  status-table test).
- **Tests.** `BB.Web.Tests/ProblemDetailsShapeTests` (every kind → its status, code, title, type and detail; table and
  severity cover every kind; severity with `Forbidden`; form answer with field, params and `errors`; non-form answers;
  `503` error id; `500` detail; JSON of `details`; every `PlatformProblems` method and `Retry-After`);
  `BB.Observability.Tests/ProblemDetailsAnswerTests` (over HTTP: malformed JSON and an empty 400, 401, 403, 404, 405,
  both 409s, 413, 429 and 500 each carry their platform code, `details`, the fixed title and type, a `detail`, a trace
  id, and an error id only on the 500; an unreadable body leaks nothing; a hand-made problem keeps its title and gets a
  code); updated `ErrorIdTests` (the 500's members), `ConcurrencyConflictTests`, `IdempotencyTests` (required and
  invalid keys assert their codes), `JobSubmissionRecoveryTests`, `WarehouseCacheInvalidationTests`, all through the
  generated definitions.
- **Gates** (2026-12-12): the developer's local stack again locked the in-tree `bin/Debug` folders, so the backend
  ran with `--artifacts-path` outside the tree and `COMPANY_BACKEND_ROOT=backend`, as in E1. `dotnet build Company.sln`
  0 warnings, 0 errors. `dotnet test Company.sln`: 50 test projects, 2,344 passed, 175 skipped (environment-gated, as
  before), 3 failed on the first run and passed on the rerun: `Inventory.Application.Tests`
  `An_update_without_a_version_is_refused` asserted the field `version` (switched to the definition's field, the E2
  decision; 18/18), `BB.Observability.Tests` `ElasticsearchUnavailableTests` (a 2 s request limit missed while 50
  projects ran at once; 93/93 alone) and `Workflow.IntegrationTests.OpenApiFileTests` (cannot run from an out-of-tree
  artifacts path, §14; passed with artifacts under `backend/bin/`). `Solution.ArchitectureTests` 198, `BB.Web.Tests`
  40, `BB.Observability.Tests` 93, `Web.Bff.Tests` 99, `BB.Jobs.Tests` 77 (+29 skipped without Oracle). Frontend:
  `npm run typecheck`, `npm run lint`, `npm test` (41 files, 303 tests) and `npm run build` pass. Not checked in a
  browser (no screen changed: the SPA reads the same members plus `details`); E6 checks the screens.

### Phase E3: Business service catalogs (Sales, Inventory, Identity, Authorization, Audit, BB.Jobs, Web.Bff)

- Catalogs through the tool, `*Errors` classes built from definitions, tests and OpenAPI texts updated, frontend
  maps/literals of these services switched to generated constants.
- Hand-made problems of these owners moved to `PlatformProblems` / `ToProblem()` (Web.Bff `AuthEndpoints`, Identity
  `AccountEndpoints`, `BB.Jobs` management endpoints, Web.Bff jobs overview / client errors).
- Done when: no string-literal code is left in these owners; their tests and the frontend gates pass.

#### As built (phase E3, 2026-12-12)

- **Catalogs** (all through `ErrorCatalog init` / `add`, 103 codes; list in `docs/reference/ERROR-CATALOG.md`):

  | Owner | Catalog | Class | Codes |
  |---|---|---|---|
  | SAL | `Sales.Domain/Errors` | `SalesErrorCodes` | 16 (11 VAL, 2 BUS, 3 INT) |
  | INV | `Inventory.Domain/Errors` | `InventoryErrorCodes` | 10 (8 VAL, 2 BUS) |
  | IDN | `Identity.Domain/Errors` | `IdentityErrorCodes` | 22 (15 VAL, 5 BUS, 2 SEC) |
  | AZN | `AuthZ.Domain/Errors` | `AuthorizationErrorCodes` | 16 (11 VAL, 5 BUS) |
  | AUD | `Audit.Domain/Errors` | `AuditErrorCodes` | 7 (6 VAL, 1 BUS) |
  | JOB | `BB.Jobs/Errors` | `JobErrorCodes` | 16 (8 VAL, 8 BUS) |
  | BFF | `Web.Bff/Errors` | `BffErrorCodes` | 16 (9 VAL, 1 SYS, 1 SEC, 5 INT) |

- **`*Errors` classes** keep their place and API and are built from the definitions (`CustomerErrors`,
  `WarehouseErrors`, `UserErrors`, `PermissionCatalogErrors`, `RoleErrors`, `UserAccessErrors`, `AuditErrors`); so are
  the errors made elsewhere (`Email`, the purge validators, `ListCustomersQueryHandler`, `ChangePasswordCommandHandler`,
  `RevokeUserSessionsCommandHandler`, `ListAuditUsersQueryHandler`, `SearchAuditTrailQueryHandler`). Changes on the
  way: fields are the catalog's PascalCase names (Authorization used `name`, `permissions`, …; the SPA lower-cases the
  first letter, so forms still read `name`); messages carry no ids (a `NotFound(id)` method keeps its parameter for its
  callers, the text names no id); limits are `{min}` / `{max}` params; `AuditErrors.Category` and Identity's `SessionNotFound`
  became fields. Kinds were kept: every old type matched its meaning (`Role.SystemReadOnly` stays `Conflict`: the roles
  screen shows it on the form, and a `403` is not a form answer). The Sales and Inventory purge jobs now name field and
  code in the `JobInputException` text.
- **Hand-made problems moved:** Identity `AccountEndpoints` (`SEC-IDN-0001` / `SEC-IDN-0002` through
  `PlatformProblems.Of`, `lockedUntilUtc` kept as an extension), `BB.Jobs` management endpoints (every answer through
  `PlatformProblems.Of` / `ToProblem()`; StartRun's input errors are `VAL-JOB-0001` on `input` / `input.<field>` and keep
  the schema's specific English text, which the jobs screen shows until E6), Web.Bff (`AuthEndpoints`,
  `JobsOverviewEndpoints`, `ClientErrorEndpoints`, the auth rate limiter with `SEC-PLT-0001`) through a small internal
  `BffProblems` over `ErrorProblems.Create` (Web.Bff has no `BB.Web`), `Platform.Authorization.Client`'s optional
  `/me/permissions` 503 (`INT-PLT-0001`: the client cannot reference the AZN catalog).
- **Decision (§14) proxy answers:** Web.Bff's `ProxyErrorMiddleware` now always answers **`503`** with an error id:
  `INT-BFF-0005` (`Service.TimedOut`) when YARP reports `504`, `INT-BFF-0004` (`Service.Unavailable`) otherwise. `502` /
  `504` are gone, so every gateway answer is in §5's table.
- **Decision (§14) `JOB_SUBMISSIONS.RESULT_CODE`:** new rows store the numbered code (`BUS-JOB-…`) and the HTTP status
  of its kind. A replay looks the stored code up among the JOB definitions a submission can be refused with
  (`Definition.NotFound`, `Definition.ManualRunDisabled`, `Run.NotFound`, `Run.NotRetryable`, `Run.NotCancellable`);
  anything else (an old `jobs.*` row) replays as `BUS-JOB-0008` `Submission.Rejected` (`409`). Old rows are not
  rewritten: they exist only in development databases and retention deletes them after 7 days.
- **Web.Bff "permissions loading"** is `INT-BFF-0003` (a `503` while the user's permissions are not yet loaded).
- **OpenAPI:** Sales' create-customer and Identity's sign-in descriptions name codes from their definitions
  (`code.Code`, `code.Name`). The checked-in orval clients `generated/sales/sales.ts` and `generated/identity/identity.ts`
  were regenerated: the running stack served the previous build, so the live documents were saved, regenerated
  unchanged first (identical to the checked-in clients), then only the two descriptions were replaced by the text the
  new code emits and regenerated (4 lines changed).
- **Frontend:** `ErrorCodes` re-exported from `@shared/api/problemDetails` (features may not import generated runtime
  code); the customers, roles, users, user-roles, login and jobs screens and their tests use the constants; the maps
  stay (E6 removes them). The jobs run form maps `RunAtUtc` to its `runAt` field.
- **Docs:** 02 §4 (reference shape, value objects, OpenAPI texts), 06 §forms, Constitution 5.4 / 5.6 rolling-out notes
  (only E4's owners left), `README.md` (gateway `503`), a note under BACKGROUND-JOBS-PLAN's J5 route table.
- **Gates** (2026-12-12, same environment as E1/E2: `--artifacts-path` outside the tree,
  `COMPANY_BACKEND_ROOT=backend`): `dotnet build Company.sln` 0 warnings, 0 errors. `dotnet test Company.sln`: 51 test
  projects, 2,344 passed, 175 skipped (environment-gated, as before). The first run found 5 real failures, all fixed:
  AuthZ tests asserting the old lowercase fields `name` / `permissions` (now the catalog's `Name` / `Permissions`, and
  the permission test also asserts `VAL-AZN-0011`), and the Sales / Inventory worker tests expecting the purge job's
  failure text to name `OlderThanDays` (the job now writes field, message and code). The final run had 3 failures that
  pass alone and do not touch E3 code: `BB.Caching.Tests` `RedisDownTests.Memory_still_caches_hits` (42/42 alone) and
  `BB.Observability.Tests` `ElasticsearchUnavailableTests` (93/93 alone), both timing limits missed while 51 projects
  ran at once, and `Workflow.IntegrationTests.OpenApiFileTests` (§14; passed with artifacts under `backend/bin/`).
  `ErrorCatalog check`: catalogs valid, generated files current. Frontend: `npm run typecheck`, `npm run lint`,
  `npm test` (41 files, 304 tests) and `npm run build` pass. Not checked in a browser (the screens read the same
  members; E6 checks them).

### Phase E4: Workflow and Integration catalogs

- Workflow (`WFL`, about 60 codes): catalog, `Forbidden` for the four not-permitted codes and removal of the hand-made
  403 in `WorkflowEndpoints`.
- Integration (`ITG`): catalog, `CallOutcome` → code table (§8), `vendorCode` in `params`, `Preconditions` (412/428/400)
  and the partner gateway answers on `PlatformProblems` with generic codes (Constitution 6.1 kept).
- String factories `Error.Validation(string…)` etc. removed; `ErrorRulesTests` (only definitions, no hand-made
  problems) switched on.
- Done when: every code in the backend comes from a catalog; the rules tests pass.

#### As built (phase E4, 2026-12-12)

- **Catalogs** (through `ErrorCatalog init` / `add` only; list in `docs/reference/ERROR-CATALOG.md`):

  | Owner | Catalog | Class | Codes |
  |---|---|---|---|
  | WFL | `Workflow.Domain/Errors` | `WorkflowErrorCodes` | 58 (15 VAL, 41 BUS, 2 SYS) |
  | ITG | `Integration.Domain/Errors` | `IntegrationErrorCodes` | 60 (34 VAL, 13 BUS, 4 SEC, 7 INT, 2 SYS) |
  | PLT | `BB.Domain/Errors` | `PlatformErrorCodes` | +1: `INT-PLT-0002` `Dependency.Rejected` (Unprocessable), now 19 |

- **Workflow.** `WorkflowErrors` keeps its place and API and is built from the definitions; so are the cursor and
  history page errors (`List.Page.Invalid`, `History.Page.Invalid`, with `{min}` / `{max}`), the Kafka command answers
  (`SYS-WFL` `Command.TooLarge`, `Command.KeyReused`: protocol, not business) and the person check (`Person.Groups.Invalid`
  instead of `Person.NotFound` turned into a validation error). The four not-permitted errors (`Action.NotPermitted`,
  `Task.NotCandidate`, `Task.NotHolder`, `Case.StartNotPermitted`) are `BUS-WFL-0001`–`0004` of kind **`Forbidden`**;
  `WorkflowErrors.Forbidden` / `IsForbidden` and the hand-made 403 of `WorkflowEndpoints` are gone, `ToProblem()` answers
  403. Sites that refine the English text or the field keep doing so with `with { Message, Field }` (definition
  findings, migration problems, variable keys); `AdministrationService.Refuse` takes the setting's or the calendar's
  error instead of rewriting a code. Kept on purpose: the process-level `errorCode` of `FailJob` and definitions (D18),
  the engine's data causes (`DeadlineUnresolved`) and definition finding codes inside the English detail, and the text
  of `RAISE_APPLICATION_ERROR(-20041, …)` in an applied migration (matched by number, never shown; migrations are
  history). `Platform.Workflow.Client` names no API code (only D18's), so it did not change. The Kafka
  `CommandRejected` sample and `asyncapi.json` carry the numbered code; `openapi.json` did not change (the 403 was
  already documented); README and `INTEGRATION-GUIDE.md` name codes by name.
- **§14 step-visit check, decided:** its own code `VAL-WFL-0002` `Action.StepVisit.Required` (field `StepVisit`) instead
  of `SYS-PLT-0003` with another message: the platform code's Arabic and English text speak of a record's version, which
  would be the wrong message for the user, and the step visit is the case's own token in the action's body.
- **Integration.** `ConnectionErrors`, `PartnerErrors`, `BindingErrors`, `CallErrors` (the calls log: `CallLog.*`),
  `InboundMessageErrors`, `AsyncRequestErrors`, `PolicyValues`, the purge validators (one pair of codes per purge, as in
  Sales), `SetConnectionSecret`, `SetBinding` and `ConnectionSecret.ValidateName` (now the same
  `Connection.Secret.Unknown` as the connection's check) are on definitions; the string constants `TooManyActiveKeysCode`
  / `WrongStateCode` are gone. Messages name no ids; a connector's own reason for a bad setting stays the English detail
  on `settings.<field>`. Catalog fields are PascalCase as in E3 (`Name`, `RateLimitPerMinute`; the SPA lower-cases the
  first letter); fields chosen at the site (`settings.x`, the policy fields) are unchanged. The purge job's input
  failure names field, message and code (as Sales / Inventory).
- **`CallOutcome` → code (§8):** `Integration.Domain.Calls.CallOutcomeErrors.Of(outcome, vendorCode, errorId)`, one `ITG`
  code per failed outcome (`Call.Rejected` `INT` / Unprocessable, `Call.Invalid` `VAL`, `Call.Disabled`,
  `Call.NotConfigured`, `Call.Unavailable`, `Call.Timeout` `INT` / Unavailable, `Call.Forbidden` `SEC` / Forbidden), the
  vendor's code only as `params.vendorCode` (never the message), the error id on the error. The invokers do not call it
  yet: they return `CallOutcome`s over gRPC, and making the outcome travel as a code is E5's (§7).
- **`Platform.Integration.Client` `ToProblem()`** (a caller passing a failure on) cannot name `ITG` codes (it references
  only `Integration.Contracts`, like the AuthZ client in E3), so it answers with platform codes over `ErrorProblems`:
  Rejected → `422 INT-PLT-0002` (new, `params.vendorCode`), Disabled / NotConfigured / Unavailable / **Timeout** →
  `503 INT-PLT-0001` (was 504; §5 has no 504), Invalid / Forbidden → `500 SYS-PLT-0001`; `outcome`, `callId` and the
  call's `errorId` as before. Before, it put the vendor's code (or `Integration.<Outcome>`) in `codes`, against D15.
- **`Preconditions`** (§14): stale `If-Match` → `PlatformProblems.PreconditionFailed()` (`412 SYS-PLT-0014`), missing →
  `PreconditionRequired()` (`428 SYS-PLT-0013`), malformed → `PreconditionInvalid()` (`400 SYS-PLT-0015`), missing
  `Idempotency-Key` → `IdempotencyKeyRequired()` (`400 SYS-PLT-0005`). The SPA's `isStale` keys on the status 412 and now
  also on `SYS-PLT-0014`; the integrations mock answers with the real codes.
- **Partner gateway** (Constitution 6.1 kept): `Integration.Infrastructure.Inbound.GatewayProblems` (the gateway has no
  `BB.Web`) over `ErrorProblems.Create`, one generic code per status: 401 `SEC-ITG-0002` `Gateway.Authentication.Failed`
  (every authentication refusal, the reason only logged), 403 `SEC-ITG-0003`, 429 `SEC-ITG-0004` (+ `Retry-After`), 413
  `SYS-ITG-0001` (`{max}` bytes), 414 `SYS-ITG-0002`, 400 `VAL-ITG-0034` `Gateway.Request.Invalid` (the English detail
  says what to send: event id, UTF-8, a repeated parameter, or the connector's reason), 422 `INT-ITG-0006`
  `Gateway.Query.Refused` (the connector's code as `params.vendorCode`, its message as detail, and the `errorId`
  extension the partner could quote before), 503 `INT-ITG-0007` with the error id.
- **`Error` closed (D8):** the string factories are removed; `Error` is no longer a positional record: its constructor
  is internal to `BB.Domain`, and `Code`, `Type` and `Name` have `internal init`, so `with { Code = … }` does not compile
  outside `BB.Domain`. `Message`, `Field`, `ErrorId` and `Params` stay settable with `with` (a more precise English text,
  another field, the logged error id, `vendorCode`). Tests use generated definitions or a test-only `ErrorCode` that
  borrows a platform code's `.Code` (`BB.Web.Tests`; the `PLT` catalog has no `UriTooLong` code), never a typed code.
- **Rules switched on** (`Solution.ArchitectureTests/ErrorRulesTests`, named in Constitution 5.7 and 10):
  `Errors_come_only_from_catalog_definitions` (reflection: `Error` closed; source: no typed `<CAT>-<SVC>-<NNNN>` literal
  outside `*.g.cs` and the tool + its tests, no string factory, no `new ErrorCode(` outside the generated files,
  `BB.Domain` and test projects) and `No_hand_made_problem_answers` (no `Results.Problem` / `TypedResults.Problem` /
  `ValidationProblem` / bare `NotFound()`… / `new ProblemDetails` / `new ProblemDetailsContext` / `StatusCode = 4xx|5xx`
  outside `BB.Web`, `BB.Observability`, test projects and an allowlist with a reason per entry: Web.Bff `BffProblems` and
  `ProxyErrorMiddleware`, AuthZ client `MePermissionsEndpoint`, Integration `GatewayProblems`, the Integration client's
  `IntegrationResultHttpExtensions` (these five must call `ErrorProblems.Create`), `BB.Grpc` `GrpcPortGuard` and Identity's
  `SessionCookie` (bare 401 / 403 / 404 that the status-code pages complete with their platform code), Identity's OpenID
  Connect `ConnectEndpoints` (protocol answers) and `Tools/MockPartner` (imitates a third party)), plus
  `Every_allowed_hand_made_answer_still_exists_and_keeps_its_reason` and `The_rules_see_the_whole_backend`. Checked by
  planting a typed code, a `Results.Problem` and a `new ErrorCode` in a scratch file: all three were reported.
- **Tests added:** `Workflow.IntegrationTests/ErrorAnswerTests` (the four errors are 403 with their `BUS` code, every
  Workflow error is a distinct `WFL` code, only the four are 403), `Integration.Domain.Tests/CallOutcomeErrorsTests`
  (§8 table, `vendorCode` only as a param), `Integration.IntegrationTests/ErrorAnswerTests` (412 / 428 / 400 codes, the
  gateway's code, title and `Retry-After` per status, no reason in a 401, `vendorCode` and error id on a 422),
  `ErrorCodeTests` (no constructor or factory, code / kind / name not settable, `with` keeps the definition), the
  frontend's `requests.test.ts` (`isStale`). Changed: `ResultHttpExtensionsTests` and `ProblemDetailsShapeTests` on
  definitions, `SyncInvocationTests.ToProblem_maps_each_outcome_with_its_ids` (the codes, `vendorCode` in params and not
  in the detail, 503 for a timeout), `RetentionTests` (asserts the exact codes of both purges), the Workflow tests that
  named codes, the integrations screen tests (problem bodies with real codes).
- **Frontend.** No workflow screen reads a code; the integrations module and its mock use `ErrorCodes` from
  `@shared/api/problemDetails`. No orval client changed: Workflow's `openapi.json` is unchanged (its test passes) and no
  Integration endpoint description names a code.
- **Docs:** Constitution 5.4 / 5.6 / 5.7, 02 §4 and §8, 05 §7 / §8, 10, `INTEGRATION-PLAN.md` §7, Workflow README and
  `INTEGRATION-GUIDE.md`.
- **Gates** (2026-12-12, same environment as E1–E3: `--artifacts-path` outside the tree,
  `COMPANY_BACKEND_ROOT=backend`): `dotnet build Company.sln` 0 warnings, 0 errors. `dotnet test Company.sln`: 51 test
  projects, 2,384 passed, 175 skipped (environment-gated, as before; 83 of them `BB.Jobs.OracleStorage.Tests`, whose
  summary line was lost in the interleaved output and which was rerun alone). Two failures in the full run, both green
  alone and outside E4's code paths: `Web.Bff.Tests` `JobsOverviewTests.A_worker_that_answers_401_or_403_is_forbidden_without_a_warning`
  (the fake workers answered too late while 51 projects ran, so `unavailable` instead of `forbidden`; 15/15 alone) and
  `Workflow.IntegrationTests.OpenApiFileTests` (§14; passed with artifacts under `backend/bin/`, so Workflow's
  `openapi.json` is current). `Solution.ArchitectureTests` 202 (the 4 new `ErrorRulesTests` included), `ErrorCatalog
  check`: catalogs valid, generated files current. A search for `<CAT>-<SVC>-<NNNN>` literals in `backend/**/*.cs` finds
  them only in `*.g.cs`, the catalog tool and its tests (the rule above); outside C# only in Workflow's
  service-generated `openapi.json` / `asyncapi.json` and the `CommandRejected` contract sample they are built from.
  Frontend: `npm run typecheck`, `npm run lint`, `npm test` (42 files, 307 tests) and `npm run build` pass. Not checked
  in a browser (no screen changed what it shows; E6 checks the screens).

### Phase E5: Exception handling at the other boundaries and observability

- gRPC: `ToRpcStatus()` / `ErrorInfo` on the server, `RpcException` → `Error` on the client in `BB.Grpc`; Sales and
  Integration gRPC services and their clients use it.
- Kafka: `.dlq` headers `error.code`, `error.id`, `error.kind`; permanent business refusals not retried.
- Jobs: failed run records its code; Integration invokers map outcomes to codes.
- `No_catch_all_in_services` test with its allowlist; any service catch-all found is fixed or justified.
- Request log field `error.code`, failure metric, 07 and `METRICS.md` updated.
- Done when: each boundary has a test proving the code and error id travel; gates pass.

#### As built (phase E5, 2026-12-12)

- **One sanctioned path for a received code (§14, D8):** `Error.Received(code, kind, message, field, params, errorId)`,
  internal to `BB.Domain` and visible only to `BB.Grpc` (`InternalsVisibleTo`). It returns null for a code that is not
  `^(VAL|BUS|SEC|INT|SYS)-[A-Z]{3}-[0-9]{4}$` or a kind that is not defined, so nothing else can invent a code and
  `Error` stays closed.
- **gRPC (`BB.Grpc.GrpcErrors`).** Server: `throw result.ToRpcException([trailers])` writes a `google.rpc.Status` in
  `grpc-status-details-bin` with one `ErrorInfo` per error (`reason` = code, `domain` = owner, `metadata` = params as
  invariant strings plus the reserved `error-kind`, `error-message`, `error-field`, `error-id`: hyphenated, so a camelCase
  placeholder never collides) and a `BadRequest` for field errors; the status is the most severe kind's
  (`GrpcErrors.Statuses`, one row per `ErrorType`, tested): Validation / PayloadTooLarge / UriTooLong `INVALID_ARGUMENT`,
  Unauthenticated, Forbidden `PERMISSION_DENIED`, NotFound, Conflict **`ABORTED`** (the plan allowed `ALREADY_EXISTS` or
  `ABORTED`; one was needed, and ours mean "the state changed or the value is in use: re-read"), Precondition* and
  Unprocessable `FAILED_PRECONDITION`, TooManyRequests `RESOURCE_EXHAUSTED`, Unexpected `INTERNAL`, Unavailable
  `UNAVAILABLE`. PayloadTooLarge is not `RESOURCE_EXHAUSTED` because the client's circuit breaker counts that one as the
  server's failure. `ServerExceptionInterceptor` answers `INTERNAL` with `ErrorInfo(SYS-PLT-0001)` (the fixed message,
  never the exception's) and the `error-id` trailer; `ValidationInterceptor` answers `INVALID_ARGUMENT` with one
  `SYS-PLT-0009` per field (its message the validator's description) and keeps its old status text. Client:
  `exception.ToErrors()` / `ToError()` (most severe) / `ToResult()` / `ToResult<T>()` decode the `ErrorInfo`s (an
  entry without a well-formed code is ignored); without any, `UNAVAILABLE`, `DEADLINE_EXCEEDED`, `RESOURCE_EXHAUSTED`
  (circuit open) and an unrequested `CANCELLED` are `INT-PLT-0001`, anything else `SYS-PLT-0001`, both with the error id.
  That id comes from the new `ClientErrorInterceptor` (unary calls, outside the deadline and breaker interceptors): for a
  failure that carries no error of ours and was not cancelled by the caller, it logs **once** (`Warning` when the target
  did not answer, `Error` otherwise; category `BB.Grpc.Client`, `error.id` in scope) and adds the id as the `error-id`
  trailer, or keeps the server's. Used by Sales' `SalesInternalGrpcService` (`throw result.ToRpcException()`),
  Integration's capability services and their client, and Integration's `SalesCustomerDirectory` (Sales' validation
  error stays the partner's invalid input with Sales' message, the rest is transient with the code and error id; the
  tax-number mapping is unchanged).
- **Integration codes cross gRPC (§14 item closed).** Business outcomes travel in `OK` replies, so the `ITG` error
  (`SyncResult.Error` = `CallOutcomeErrors.Of(outcome, rejectionCode, errorId)`) goes in a new **optional** field
  `CallInfo.error_status = 6` (`bytes`: the `google.rpc.Status` above, written with `ToRpcStatus([error]).ToByteString()`
  and read with `GrpcErrors.ErrorsOf(bytes, errorId)`). A `bytes` field rather than an imported `google.rpc.Status`
  message keeps the protos free of a new Buf dependency; an additive optional field is compatible both ways (an older
  client ignores it, a newer client falls back to the platform codes without it). Forbidden is `PERMISSION_DENIED`
  with `ErrorInfo(SEC-ITG-0001)` and the two trailers. `Platform.Integration.Client`: `IntegrationResult.Error` (from
  the field, or from the failure status); `ToProblem()` passes a received Unprocessable / Unavailable error on (`422
  INT-ITG-0001` with `vendorCode`, `503 INT-ITG-0002`…`0005`, the call's error id); a reply without it keeps E4's
  platform codes; Invalid and Forbidden stay `500 SYS-PLT-0001` (the caller's bug or configuration, never the user's
  input, even though their `VAL` / `SEC` code arrives). A reply without `CallInfo`, or a `Success` without a result, is
  `INT-PLT-0001` with a new error id.
- **Kafka (`BB.Messaging`, §14 item closed).** `HandleAsync` returns an `InboxHandling` (`bool` and `Result` convert
  implicitly; every consumer changed its signature only). A refusal saves nothing and writes no inbox row, so a replay
  from `.dlq` is handled normally. All-permanent errors (any kind but Unavailable / Unexpected) → logged at `Warning`
  with `error.code` and `error.id` and dead-lettered **at the first attempt**; a refusal with an Unavailable or
  Unexpected error is retried like an exception (its code on the retry line and on the `.dlq` copy). With
  `Kafka:ConsumerMaxAttempts = 0` (dead-lettering off) a permanent refusal is retried too, as that switch promises.
  Exceptions keep the retry policy. Every `.dlq` copy adds `error.code`, `error.id` (the id of its log line) and
  `error.kind` (`transient` / `permanent`, `MessageHeaders.ErrorKinds`). `dlq-error` was `Type: message` of the
  exception, against Constitution 5.7; it is now the type only, or `code: message` per refusal error.
- **Jobs (`BB.Jobs`).** A failed attempt records its code: `JOB_RUNS.ERROR_CODE` (`VARCHAR2(20)`, nullable, cleared on
  success or skip; migration `20261212180000_JobRunErrorCode` in Sales, Inventory and Integration, written by hand
  like the earlier job-history migrations because no `dotnet-ef` tool is installed; the model snapshots were updated),
  `errorCode` at the end of `JobRunDto` and `JobRunDetailsDto` (nullable with a default: additive), and `error.code` on
  the failure line. Code: the first error of `JobFailedException(Result)` (new; `result.ThrowIfFailed()`) or
  `JobInputException(errors)` (new; the purge jobs of Sales, Inventory and Integration now throw it, so their run records
  their `VAL` code and the text is unchanged), `VAL-JOB-0001` for an input BB.Jobs refused, `BUS-JOB-0002` for an
  unknown definition, `SYS-PLT-0001` for anything else (timeouts and `JobFailedException(string)` included).
  `JOB_RUN_EVENTS` has no code (its rows keep the error id). The frontend's generated jobs client is not regenerated:
  orval reads the document from a running worker, the field is additive, and E6 (the screens that show codes) does it.
- **`No_catch_all_in_services`** (`ErrorRulesTests`): in `Services/`, `Platform/` and `BFF/` (tests and `*.g.cs`
  excepted), a bare `catch` or `catch (Exception …)` is a catch-all unless its `when` filter, or one top-level `&&`
  part of it, is `e is X [or Y …]` without `Exception` and without `not`. 21 files are allowed with a count and a reason
  each: Web.Bff's key-ring and Redis predicates (`IsKeyRingUnavailable`, `IsRedisFailure`: they name the types), hosted
  loops that must outlive one failed pass (Audit retention, AuthZ snapshot reconciler and client snapshot consumer, the
  Integration pumps and backlog monitor, Notification's consumers and backplane resync, Workflow's metrics collector and
  worker), the outbound-integration boundary of §7 (Integration's invokers, connection test, inbound mapper and query
  runner: a partner's connector code, plus calls-log writes that must not undo the call) and Workflow's
  `IsContention` predicate. Companion tests: every entry still exists, has a reason and a positive count; a theory pins
  the classification. Fixed instead of allowed: Workflow's `SchemaReadinessCheck` (narrowed to `DbException`,
  `InvalidOperationException`, `TimeoutException`) and `WorkflowWorker`'s timer failure, which stored the exception's
  message on the timer and now stores `SYS-PLT-0001 (error id …)` and logs once with `error.id` and `error.code`.
- **Observability.** The problem details hook of `AddPlatformObservability` keeps the answer's `codes` in
  `HttpContext.Items` (`SetErrorCodes`, the same pattern as the error id) and counts them; the request line adds
  `error.code` (the most severe code, ECS) and, for several, `error_codes` (comma-separated; `labels.error_codes` in
  Elasticsearch, since ECS has no such field: the plan's `error.codes`). Metric: counter `company.http.server.failures`
  (Prometheus `company_http_server_failures_total{error_code, http_response_status_code}`) on a new meter
  **`Company.Http`** in `BB.Observability` (the plan named `Company.Web`, but Web.Bff and the gateways have no `BB.Web`,
  and the hook is in `BB.Observability`), one count per distinct code of every problem the host writes itself (Web.Bff
  does not count a service's problem it passes on). A counter of its own rather than an `error.code` tag on
  `http.server.request.duration`: that histogram has a dozen buckets per series, and a code tag would multiply them for
  every route; here the label values are the closed list of catalog codes. No `service` tag: the exporter adds the
  resource's `service_name`. `MetricsDeployRulesTests` unchanged and green (no alert or panel uses the series yet).
- **Tests added:** `BB.Grpc.Tests` (a failed `Result` reaches the caller with codes, fields, params and the most severe
  status; `SYS-PLT-0001` with the server's error id and no exception text; `SYS-PLT-0009` per field; a dead target and a
  passed deadline are `INT-PLT-0001` with the id of the one `BB.Grpc.Client` log line; a server failure is not logged
  again by the client; malformed received codes are ignored; every kind has a status), `Integration.IntegrationTests`
  `CallInfoErrorTests` (each failed outcome's `ITG` code and error id in `CallInfo.error_status`, Forbidden's
  `ErrorInfo`), `Platform.Integration.Client.Tests` (the `ITG` code up to `ToProblem()` for a refusal and an outage;
  Forbidden stays 500), `Integration.Application.Tests` `SalesCustomerDirectoryTests`, `BB.Messaging.Tests`
  `DeadLetterTests` (the error headers and the log line's id; a permanent refusal dead-lettered at attempt 1 with no
  inbox row and no `Error` line; a transient refusal retried then dead-lettered as `transient`; dead-lettering off; the
  exception's text no longer in `dlq-error`), `BB.Jobs.Tests` (each path's code on the failure and its log line, a
  failed `Result` through `ThrowIfFailed`, the purge jobs' `JobInputException(errors)`; the Oracle tests assert the
  run's `ErrorCode` and the API's `errorCode`), `BB.Observability.Tests` `ErrorCodeObservabilityTests` (the request line's
  `error.code` / `error_codes` / `error.id` for a refusal, a 500 and a pipeline 403, none on a success, the series in
  `/metrics`), `ErrorRulesTests` (the rule, its allowlist test and the classification theory).
- **Docs:** Constitution 5.7, 02 §10, 05 §5 / §7 / §8, 07 §2 / §5, 08 §3, 10, `METRICS.md`, `EVENT-COMPATIBILITY.md`,
  `INTEGRATION-PLAN.md` §7.
- **Gates** (2026-12-12, same environment as E1–E4: `--artifacts-path` outside the tree,
  `COMPANY_BACKEND_ROOT=backend`): `dotnet build Company.sln` 0 warnings, 0 errors. `dotnet test Company.sln`: 51 test
  projects, 2,433 passed, 175 skipped (environment-gated, Oracle / live Kafka / live partner: `BB.Jobs.OracleStorage.Tests`
  83, `Integration.IntegrationTests` 43, `BB.Jobs.Tests` 29 (its Oracle tests, which now also assert `ErrorCode`),
  `BB.Messaging.Tests` 7, `Workflow.IntegrationTests` 7, `Workflow.Conformance` 3, `Sales.IntegrationTests` 3), 2 failed:
  `ErrorRulesTests.Errors_come_only_from_catalog_definitions` caught typed codes in the new tests (now generated
  definitions, test-only codes borrowing a platform code's `.Code`, and `Platform.Integration.Client.Tests` references
  `Integration.Domain` for the real `ITG` codes); after the fix the eight changed test projects were rerun and pass
  (`Solution.ArchitectureTests` 213). `Workflow.IntegrationTests.OpenApiFileTests` (§14, unchanged) passes with
  artifacts under `backend/bin/`. No timing test flaked this time. `ErrorCatalog check`: catalogs valid, generated files
  current (no code added in E5). Frontend not changed (no gates run). `buf` is not installed here: the CI job `protos`
  checks the new `CallInfo` field.

### Phase E6: Frontend

- `errors` i18n namespace from the generated bundles; generic `fieldErrorsFor(error)`; shared failure presenter with
  code and error id; per-feature `ErrorCodeMap`s removed; old problem members no longer read.
- Tests for the shared mapping and each migrated screen; 06-FRONTEND updated.
- Done when: the four frontend gates pass, screens checked in the browser in Arabic and English (a field error, a
  conflict, a 500 with its error id).

#### As built (phase E6, 2026-12-12)

- **`errors` namespace.** `shared/i18n/config.ts` registers the generated `messages.ar.json` / `messages.en.json` as the
  i18n namespace `errors` (static JSON imports; `ERRORS_NAMESPACE`), and refuses a hand-made `locales/*/errors.json`. The
  generator output did not need to change (its `{{name}}` placeholders are i18next's), so `backend/Tools/ErrorCatalog`
  is untouched. Values are passed with i18next's `replace` option, so a placeholder can never act as an option
  (`count`, `lng`).
- **`shared/api/problemDetails.ts`.** `fieldErrorsFor(error, lng?)` needs no map: each `details` entry with a `field`
  gives the camelCase form path (first letter lower-cased, as before: `Email` → `email`, `input.batchSize`,
  `settings.baseUrl`) the catalog message of its code with its `params`; an entry without a field goes under `''` (the
  form's general error); an unknown code (newer backend) gives the English `detail`; the first error of a field wins.
  It answers only form statuses (400 / 409 / 422) and is `undefined` for a stale save (`409 SYS-PLT-0002`), other
  statuses, network and JavaScript errors, which go to the presenter. `lng` (default: current language) exists so a page
  memoizes on `[error, i18n.language]` and the messages follow a language switch without a lint exception. New:
  `errorCodeMessage(code, params?, lng?)` (null for an unknown code), `problemMessage(error, lng?)` (first code's message,
  else `detail` for an unknown code, else `statusMessage`; "cannot reach the server" for a `NetworkError`; null for other
  errors), `statusMessage(status, lng?)` (`common:errors.status.<400|401|403|404|409|413|422|429|500|503|other>`, Arabic
  and English), `hasFieldErrors`. **Old members no longer read:** `ApiError.fieldErrors` (which read `errors`) and
  `ErrorCodeMap` are removed; `errors` is never read. `ApiError.codes` / `problemCodes` now read `details` and fall back to
  `codes` **only for an answer without `details`** (the "still the contract" case: Constitution 5.6 keeps `codes` in
  every answer, and an idempotent answer replayed from before E2 has only it); malformed `details` entries are dropped.
- **One presenter.** `ErrorAlert` (the existing alert; no toast library was added) is the shared presenter of a failure
  no field owns: the caller's title (what failed), then `problemMessage` (message by code, else by status), the line
  "Error code: `BUS-…`" (`<bdi dir="ltr">`), and for a 5xx (`500`, `503`) the existing `ErrorReference` (error id, else
  trace id, copy button, "send this number to support"). A stale save keeps the common conflict title and text, now with
  its code. New `ErrorAlert.module.scss` (logical layout only; stylelint passes). `LoadError` keeps its 403 branch and
  uses `ErrorAlert` for the rest, so every read failure got the same body. All 92 call sites benefit without change;
  titles computed from a status or a code were removed instead (roles, users, sessions, user roles: "forbidden" and
  "last administrator" titles; customers' tax-registry titles; the jobs run form's server title).
- **Maps removed** (and the i18n keys only they used, both languages): customers (`knownFieldErrors`,
  `verificationFailures`, the hard-coded `409 → email`, the warehouse override; keys `customers.validation.taxNumberRejected`
  / `emailTaken` / `warehouseUnknown`, `customers.taxNumberUnavailable` / `taxNumberTimedOut`), warehouses (`409 → code`;
  `warehouses.validation.codeTaken`), roles (`roleErrorCodes`; `roles.validation.nameTaken` / `permissionUnknown` /
  `systemRole`), users (`userErrorCodes`; six `users.validation.password*` keys, `emailTaken`, `userNameTaken`), user
  roles (`userRoles.lastAdministrator`), and `common:errors.forbiddenAction` (no user left). Zod's own validation keys stay
  (client-side rules). Also migrated: the sign-in page's password change (`fieldErrorsFor(...)?.newPassword`; its
  `translateError` now translates only its own `auth.*` keys, since a catalog message may contain `:` or `.`), the jobs
  run form (`serverFieldErrors` now maps `fieldErrorsFor` output to `runAt` / `input.<field>` / `''`), Integrations'
  settings tab (a `settings.<name>` error shows on that setting, the rest listed) and partner form (list of catalog
  messages). The customers and warehouses dialogs no longer pass `''` to `setError`. Code checks that are contracts keep
  reading `error.codes` with `ErrorCodes` constants: `isConcurrencyConflict`, `isIdempotencyInProgress`, the sign-in
  page's locked account (its message needs `lockedUntilUtc`), Integrations' `isStale`, `endsIdempotentAction`.
- **Jobs client.** `generated/jobs` regenerated with `npm run generate:api -- --project jobs` by E3's method: the running
  Sales.Worker serves a build from before E0, so its live document was saved, regenerated unchanged first (identical to
  the checked-in client), then `errorCode` (`{"type": ["null","string"], "default": null}`, not required: the optional
  `string? ErrorCode = null` parameter E5 appended) was added to `JobRunDto` and `JobRunDetailsDto` and the client
  regenerated from a local copy (`BFF_URL` pointed at a temporary file server): `errorCode?: string | null` in both
  models, nothing else. No other document changed in E5 (Integration's change is a gRPC field). Run details show
  "Error code" with a copy button above the error id (`details.errorCode`, `details.copyErrorCode`, Arabic and English).
- **Tests.** `problemDetails.test.ts` (every generated code has its Arabic and English message; params; unknown code →
  `detail`; field / general / nested paths; first error per field; Arabic by argument and by current language; form
  answer without `details`; non-form statuses, stale save and other errors give `undefined`; `problemMessage` and
  `statusMessage` fallbacks; `codes` read only without `details`), new `ErrorAlert.test.tsx` (message by code with the
  code left to right; error id with hint and copy for 500 and 503; Arabic; unknown code → `detail`; no code → status
  message with the trace id as reference; stale save; network and JavaScript errors), `httpClient.test.ts`,
  `runInput.test.ts`. Per screen, a server code shows its catalog message **on its field** (`toHaveAccessibleDescription`)
  in English and in Arabic: customers (409 email, 400 phone + name with `{max}`, 422 tax number in Arabic, both 503s
  with code and error id), warehouses (409 code, English and Arabic; stale save shows its code), roles (409 name, English
  and Arabic; permission `{code}` param; 409 system role above the form with its code), users (400 password `{min}` on
  `initialPassword`, English and Arabic; 409 user name), user roles (409 last administrator with code, English and
  Arabic), sign-in password change, jobs (VAL-JOB-0001 on `input.batchSize`, switching to Arabic and back; run details'
  error code in English and Arabic), Integrations (settings: a setting's error on it and the name error listed, English
  and Arabic; partners: `{max}` rate limit, English and Arabic). New test fixture `@test/fixtures/problems`
  (`problemBody` / `problemResponse`: the §6 shape, English texts from the bundle); the Integrations mock and the run
  details hook test answer with `details` too.
- **Docs.** 06-FRONTEND §2 (folders), §7.3 (forms: `fieldErrorsFor`, no maps, what still reads codes), §8 (the presenter),
  §10 (the generated `errors` namespace), §13 (`problemResponse`, field assertions in both languages);
  `frontend/README.md` "API errors".
- **Gates** (2026-12-12). Frontend: `npm run typecheck`, `npm run lint` (ESLint + stylelint), `npm test` (43 files,
  332 tests) and `npm run build` pass. No backend file changed (the catalog tool and catalogs untouched), so no backend
  gate was needed; the branch's Sales.Api and Web.Bff were built once with `--artifacts-path` (0 errors) for the browser
  check below.
- **Browser check: not done.** The developer's stack runs builds from before E0 (old string codes, no `details`), so it
  cannot show E6's behaviour. Running the branch's backend beside it was not feasible here: sign-in needs Identity's
  registered callback on port 5173 (a SPA on a spare port cannot complete it), and the branch's Sales.Api would apply
  E5's `JobRunErrorCode` migration to the developer's database on start. A check against a Vite of this session with
  the auth mock and stubbed answers needed a new entry in `.claude/launch.json`, which was refused in this environment.
  E7 must check in a browser, in Arabic and English: a field error, a conflict and a 500 / 503 with its error id.

### Phase E7: Knowledge base, recipes, full verification, pull request

- 02, 05, 06, 07, 10 and 12 (a recipe "Add an error code") updated; README §5 gaps updated; `ERROR-CATALOG.md` final;
  root and backend READMEs where they describe errors.
- Full gates on the whole solution and frontend; live calls through Web.Bff for one code of each category.
- Plan status **Done**, push the branch, open the pull request to `main`.

## 14. Still open

- ~~E2: runtime kind → HTTP table with a test against the tool's~~ Done in E2 (in `BB.Observability`'s `ErrorProblems`,
  see its As built note for why not `BB.Web`).
- ~~E2: `version` vs `Version`~~ Done in E2: `Version`, the catalog default; the SPA reads it as `version`.
- ~~E2: Constitution 7.2 and 02 §8~~ Done in E2. The root `README.md` rows that say "RFC 7807" are updated in E7.
- ~~E3: `BB.Jobs`' stored `RESULT_CODE`~~ Done in E3: new rows store `JOB` codes; old `jobs.*` rows replay as
  `BUS-JOB-0008` (see its As built note).
- ~~E3: Web.Bff's proxy `502` / `504`~~ Done in E3: always `503` with `INT-BFF-0004` / `INT-BFF-0005`.
- ~~E4: hand-made problems of Workflow and Integration; the allowlist of `No_hand_made_problem_answers`~~ Done in E4
  (every entry with its reason in the test; see its As built note).
- ~~E4: `BB.Web.Tests` on the string factories~~ Done in E4 (definitions; test-only `ErrorCode`s borrow a platform code).
- ~~E4: Integration's `Preconditions`; Workflow's step-visit check~~ Done in E4: `PlatformProblems` (412 / 428 / 400), the
  SPA's `isStale` checked; the step visit has its own code `VAL-WFL-0002`.
- ~~E5: Integration's failed outcomes as codes over gRPC; a sanctioned path for a received code~~ Done in E5:
  `CallInfo.error_status`, `Error.Received` (`BB.Grpc` only), `ToProblem()` passes the `ITG` code on.
- ~~E5: `.dlq` headers and job runs of §7~~ Done in E5 (`error.code` / `error.id` / `error.kind`; `JOB_RUNS.ERROR_CODE`).
- ~~E6: regenerate the jobs orval client and show the run's code~~ Done in E6 (from the saved document plus the E5 field;
  see its As built note).
- Some catch-alls allowed in E5 log at `Error` without an error id (Notification's consumers and `BackplaneResync`,
  `Platform.Authorization.Client`'s `SnapshotConsumer`, the metrics collectors); giving them one is a logging change
  outside E5's boundaries (LOGGING-PLAN).
- A gRPC streaming call gets no client-side error id (the `ClientErrorInterceptor` handles unary calls, the only kind
  the platform uses today).
- ~~E6: register the generated `messages.*.json` as the i18n namespace `errors`~~ Done in E6 (`shared/i18n/config.ts`).
- **E7:** the browser check E6 could not do (field error, conflict, 500 / 503 with error id, Arabic and English) against
  the branch's backend; the jobs client's `errorCode` is checked against a worker that runs the new build (regenerating
  from it must give the same two lines).
- Audit.Api's OpenAPI description still says "Errors are RFC 7807 problem details" (it reaches the generated `audit`
  client); E7's pass over "RFC 7807" texts should change it in the service and regenerate that client.
- `Workflow.IntegrationTests.OpenApiFileTests` locates `Company.sln` only by walking up from its binaries and does not
  read `COMPANY_BACKEND_ROOT` like `Solution.ArchitectureTests` does, so it fails under `--artifacts-path` outside the
  tree (seen in E1; not an E1 change, outside this plan's scope).
- The tool cannot detect that the **highest** number of a category was deleted from a catalog (a gap in the middle is
  detected); review and git history cover it.

## 15. Out of scope

- Workflow's process-level `errorCode` for routing failed jobs (D18).
- Localizing the backend's `detail` text by `Accept-Language` (D11).
- Publishing a partner-facing error catalog outside this repository.
- Changing Kafka event contracts: `IntegrationResultMessage.RejectionCode` keeps the vendor code (D15).
