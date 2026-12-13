---
paths:
  - "src/**"
  - "backend/**"
  - "frontend/**"
  - "tests/**"
  - "deploy/**"
  - "contracts/**"
  - "**/*.cs"
  - "**/*.csproj"
  - "**/*.sln"
  - "**/*.slnx"
  - "**/*.props"
  - "**/*.ts"
  - "**/*.tsx"
  - "**/*.js"
  - "**/*.jsx"
  - "**/*.css"
  - "**/*.scss"
  - "**/*.sql"
  - "**/*.cshtml"
  - "**/*.razor"
---

# Code rules

Sections of the rules that only code work needs, moved out of `CLAUDE.md` by heading and as binding as it; each is cited by its section name. Claude Code loads this file when a file matching `paths:` is read; a sub-agent, a skill run before any code is open and any other agent reads it first. The project's values are `docs/PROJECT-VALUES.md`. How this codebase applies each section, area by area (layers, errors, data, security, messaging, frontend, observability, jobs, deployment, tests, recipes), is `.factory/rules-details/code/`, indexed by its `README.md`: read the area's file before writing or reviewing its code.

## One concept, one source of truth
- Fix at the highest shared level that owns the concept, after finding every consumer; search before adding anything and extend the shared piece; share only what is the same concept. A concept several modules need is one table and one service; if the product has several subsystems, a new one joins by data, never by being named in shared code.
- Done only when the root cause, every consumer and every parallel copy are fixed and verified.
- Details: `.factory/rules-details/design-and-reuse.md`.

## One approach, never two
- Things of one kind share one convention (codes, names, formats, units, routes, DTO shapes); an outside system's difference lives at the edge, never in the schema. Dates become text, and text dates, in one place per side; a lookup the code branches on is closed.
- Every code column naming a catalogue row is a foreign key, an id, or deleted; a new unkeyed one needs the lead's word.
- Details: `.factory/rules-details/design-and-reuse.md`.

## Reuse is proved, and data access has one home
- The same query, converter, logic or repository written twice is a defect. Each coder's report lists everything it added and what it searched first; the gate checks each item against the codebase.
- Server: per table, one repository owns the writes and the tracked loads and one read store owns the reads, projected to DTOs; no query on the table lives outside the two. Client: one function per server call, one hook per resource, keys and types declared once. Logic (rules, calculations) is generic and written once.
- Details: `.factory/rules-details/design-and-reuse.md`.

## Where a file lives
- Server projects have one dependency direction; a reference the other way is a defect caught by a guard check; every project is in the solution (Project values: Solution layout and allowed dependencies). If the project has modules: each is contracts plus implementation, reached only through contracts, with no database key between modules' tables; a module is separated only when it has no edge to the shared logic or data projects (Project values: Modules).
- Server and client code live in separate trees; a misplaced file is moved with `git mv`, never copied.
- Details: `.factory/rules-details/design-and-reuse.md`.

## One type per file
Every class, record, struct, interface, enum and delegate lives in its own file named after it, in its kind folder and its folder's namespace (Project values: Naming conventions); nested types stay in their owner; generated migrations are the one exception; a guard check fails otherwise.

## Nothing left unused after a change
- A change deletes in the same change everything it leaves unused (column, property, method, endpoint, permission, setting, page, label, file) after searching every use. The report lists what it deleted and the gate checks it. Unused code no current change left is a finding, removed on the lead's approval unless small.
- Details: `.factory/rules-details/design-and-reuse.md` «Nothing left unused after a change».

## Code quality standard
- Design: one responsibility per class and method; an interface stands at a boundary or where several implementations exist today (a port with one implementation is normal; no interface inside a layer, only to mock, or over what the platform gives); async all the way with the `CancellationToken`, no `.Result`, `.Wait()`, `async void`. Readability: names in business words, comments say why, no magic values, a warning fixed or its suppression explained. Security: a permission on every endpoint, input validated on the server, ORM parameters only, no secret or personal value in a URL, log, error or fixture (an exception only as Project values: Accepted risks records), uploads checked, a resource by id only with the caller's right. Usability: loading, empty, error and success states, labels from the one label file, keyboard, contrast, text direction.
- Test at the layer that owns the rule, fail-first and deterministic, with counts before and after; the gate runs the selected checks, CHECK runs all (Project values: Check commands).
- Details: `.factory/rules-details/design-and-reuse.md` «Code quality standard».

## The authority split — the client computes for speed, the server decides for trust
- The client is never a security boundary. The server owns authentication, authorization, which data a caller receives, every rule that changes state, validation, transactions, official calculations, secrets and audit. The client owns presentation and work on data it holds, never trusted for a decision. An identity a client sends is checked against the token's; a hidden control is usability, never security. Session and lockout values: Project values: Limits and retention.
- Details: `.factory/rules-details/authority-and-logic.md`.

## The screen offers exactly what the server accepts
- One rule per action, on the server, sent to the screen as a flag per row or page; the screen never composes its own check. For the same caller and row they never differ; a disagreement is a defect fixed so the screen follows the server.
- Every check lives in the server first; access is roles and permissions only. If data is divided by a scope, a page declares what it does with the scope and carries no picker of its own.
- Details: `.factory/rules-details/authority-and-logic.md`.

## Logic lives in the logic layer only — never in a database, never in the client
- No database holds logic (no procedure, function, trigger or computed column carrying a business expression); a deployment script creates tables, keys, indexes and descriptions, nothing that runs. The client holds no business rule (what is allowed, what is next, a deadline, a derived value); it keeps presentation and the shape check of a field. A rule found on the wrong side is a finding with its row.

## Business decisions are data, not code
- What the data models (routing, who may act, grants, settings, codes) is read from the data, never a code list in logic. A behaviour that differs becomes a property of data, set by the seed and editable on its screen. A business code is spelled once, in its catalogue; generic code names none; permission codes are members of one catalogue, never strings.
- Details: `.factory/rules-details/authority-and-logic.md`.

## Database schema
- Every table and column has a comment and a name per Project values: Naming conventions. A schema change is one entity edit plus the migration tool (Project values: Migration policy); generated files are never edited by hand (Project values: Protected paths).
- Engine-specific SQL lives only in the data layer and adapters; a changed query runs on every supported engine (Project values: Stack and database engines).
- Details: `.factory/rules-details/data.md`.

## Reference data is seeded
- Every lookup and initial row is written by the seeder in the change that needs it; re-running is safe and leaves admin edits alone. A row the code stops reading is retired by the seed; no start-up code repairs an older database; a second start writes nothing.
- Details: `.factory/rules-details/data.md`.

## Settings — general and business, one default and a scope's override
- If the project keeps settings in a table: a setting has a level (general: one value; business: one default and an optional override per scope), category, name, description, type, secret and required flags. The API returns the effective value with its source; removing an override restores the default.
- A secret is stored encrypted and shown masked; no API reads it back after it is set, it is only replaced.
- Details: `.factory/rules-details/environments-and-delivery.md`.

## Errors
- An expected failure is a value, declared once in the error catalogue and returned, never thrown; an exception is for the unexpected only, handled once at each boundary. Codes follow one format, are numbered contiguously per prefix and are permanent.
- Status by semantics: 400 malformed · 401 unauthenticated · 403 not permitted · 404 absent or undisclosed · 409 conflicts with state · 412 precondition failed · 413 body too large · 414 address too long · 422 domain rule refuses · 428 precondition required · 429 too many requests · 500 unexpected · 503 a dependency unavailable or timed out, never 502 or 504. The failure shape is Project values: API envelope; a request that never reaches an action answers in this contract too.
- Details: `.factory/rules-details/contract.md`.

## API responses
- One success and one error shape (Project values: API envelope); leave only through the shared helpers. Never an entity, always a DTO; no success sentence from the server; the correlation id is the trace id, carried by `traceparent`, with no header of its own.
- The API documents itself: each endpoint owes the reference a standard exit. The smallest useful response; `count` only when paging; keyset for very large sets.
- Details: `.factory/rules-details/contract.md`.

## Support matrix and accessibility
- The support matrix (Project values) is tested in every theme the product supports and the text direction. Each entry has no horizontal overflow, reflows at 320 px and 200 % zoom, targets ≥ 24 × 24 px, contrast ≥ 4.5:1 (non-text 3:1) and a visible focus (WCAG 2.2 AA).
- Colours come from design tokens; reduced motion is honoured; unhandled failures reach the diagnostics recorder and a recoverable one an error boundary.
- Details: `.factory/rules-details/contract.md`.

## Performance
- Aggregate in the database; every list paged; read the SQL and plan of an important query, project only needed columns, no N+1; stream large bodies; one pooled `HttpClient`. Every outside call has a timeout, retry with backoff, breaker, idempotency key, correlation id and explicit failure state. Client: optimize measured bottlenecks only, virtualize large lists, debounce search, polling last. Budgets come from a measurement by P50/P95/P99 (Project values: Performance targets); «faster» is never claimed without one.
- On conflict: security, correctness, integrity, reliability, performance, maintainability.
- Details: `.factory/rules-details/runtime.md`.

## Independent work runs together — from the page to the database
- Work that does not need another's result never waits for it, at every layer: each page section has its own hook, no request waterfall; independent async server operations start together (`Task.WhenAll`, the token passed), bounded, no `Task.Run` around synchronous work. Never two operations at once on one `DbContext`; one transaction owner and one atomic save.
- A concurrency change carries a test of overlap, order, bound, cancellation and rollback, with before and after numbers.
- Details: `.factory/rules-details/runtime.md`.

## Caching
- Each lifetime is chosen, named once and read from configuration; a cached answer is held until the write that changes it clears it, time being only a backstop; a cache with no way to be cleared is unfinished. If the product has dashboards, their moving counts may expire by time. The provider is a configuration choice (memory for one instance, a shared store for several). The client cache is keyed from one key file; a write invalidates keys, never reloads the page.
- Details: `.factory/rules-details/runtime.md`.

## A request happens more than once — concurrency, jobs, offline
- Design for the duplicate (double click, two tabs, retry, race): optimistic concurrency with a declared token (the loser gets 409) and idempotency. A job is idempotent and retry-safe. If the project has a workflow engine, a job never holds workflow state; the engine does.
- If the product works offline, it is designed from the start with a command queue, the server authoritative after sync.
- Details: `.factory/rules-details/runtime.md`.

## Real-time, background jobs, search and messaging
- If the project has a real-time channel: one authenticated hub that holds no rule and calls the same services as HTTP; membership by server permission check; size and rate bounded. If it has a job runner, search store or message broker: each belongs to one module, reached through its contract; job arguments are ids; the search store is never authoritative.
- If a broker delivers an outbox: the row stays the authority and consumers are idempotent.
- Details: `.factory/rules-details/runtime.md`.

## Technical logs and business audit are two things
- Technical logs are structured with the correlation id, never a secret or a large body. Business audit is authoritative and separately queryable. One list of sensitive fields, one masking function; any logging exception is a recorded decision (Project values: Accepted risks).
- Details: `.factory/rules-details/runtime.md`.

## The service graph
- Every switch that changes a registration makes a second graph; a guard check builds each with `ValidateOnBuild` and `ValidateScopes`. A test written after a defect is put back failing once before it counts.
- Details: `.factory/rules-details/runtime.md`.

## No simulation in the code
- Nothing composes an answer an outside system should give (no stub, twin, null object); a pretend answer comes from the mock server through the real adapter. What is mocked is declared in configuration; a server outside the developer and development environments refuses to start with it non-empty.
- Details: `.factory/rules-details/outside-systems.md`.

## An integration and its mock move together
- A new or changed integration updates, in the same change, the mock's contract, one example per case, its test and a run against the mock reported in numbers. If the project keeps a catalogue of outside systems, a new outside system is also its seeded catalogue rows. The work tracker is developer tooling, not an outside system; where no real answer exists, a realistic example from the contract, labelled as such.
- Details: `.factory/rules-details/outside-systems.md`.

## Built once, configured per environment
- Nothing that differs between environments lives in source; a named options object binds it; a missing required value stops the start. Everything not needed to start and reach the database is a setting; client configuration comes from the server; files the system needs live in the repository, by relative path.
- The startup code asks for the environment by name (Project values: Environments); a secret is never echoed, logged or pasted.
- Details: `.factory/rules-details/environments-and-delivery.md`.
