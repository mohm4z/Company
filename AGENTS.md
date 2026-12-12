# Instructions for AI agents and developers

This repository has one set of engineering rules. **Read them before you write anything**, whatever tool or model you
are:

1. [`docs/knowledge-base/00-CONSTITUTION.md`](docs/knowledge-base/00-CONSTITUTION.md): the binding articles. They win
   over any other document, habit or model preference.
2. [`docs/knowledge-base/README.md`](docs/knowledge-base/README.md): the index. Read the layer files of the area you
   touch (backend, frontend, data, security, messaging, observability, jobs, deployment, testing, workflow).
3. The reference slice for your kind of work (Constitution Article 1.1): Sales → Customers for a full-stack feature.
4. Integrating a feature with the Workflow engine (start a case, human tasks, workflow jobs or events) is a different
   starting point: [`docs/knowledge-base/12-RECIPES.md`](docs/knowledge-base/12-RECIPES.md) Recipe L and
   [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md).

## Non-negotiable (short form)

- Copy the reference slices; no new pattern, library or folder kind without a written decision.
- A service that keeps data owns one Oracle schema and never touches another's; other services only through
  `*.Contracts`, Kafka (default) or gRPC via `BB.Grpc`; third parties only through the Integration service. The Sales
  template is the base for every service; platform differences (Notification, Audit, Workflow) and Integration's
  extra projects are listed in `docs/knowledge-base/01-ARCHITECTURE.md` §2.1.
- The browser reaches REST APIs only through `Web.Bff`; the realtime hub `/hubs/notification` is the one other route
  (Constitution 3.3).
- Layers: Domain → `BB.Domain` only; Application has no EF/ASP.NET/Kafka; endpoints only bind, call the handler, map
  the `Result`.
- Errors are `Result`/`Error` values made from the owner's error catalog: codes `<CAT>-<SVC>-<NNNN>` are allocated by
  `backend/Tools/ErrorCatalog`, never typed; the kind decides the HTTP status; failures leave as RFC 9457 Problem
  Details through `ToProblem()` (Constitution Article 5).
- Every user-facing endpoint: user token + `.RequirePermission(...)`. The only other policies (internal gRPC service
  tokens, signed partner requests, sign-in, health/API documents, direct-only `/metrics`, the realtime hub) are listed
  in Constitution 6.1; a business endpoint never uses them.
- Creates: `.WithIdempotency()` and an idempotency key from the frontend, except an endpoint that returns a one-time
  secret (`CreatePartnerKey`): no filter and no key, so its answer is never stored or replayed (Constitution 6.6, 7.3).
  Decide whether replay must be atomic with the write (`atomic: true`); the default path is not exactly-once.
- Updates: `Version` + `Concurrency.Check`; a stale edit is `409` (reference) or, in Integration's management API,
  `If-Match` → `412` / `428` (Constitution 7.2). The screen shows the conflict and reloads; it never resends silently.
- Events and realtime messages through the outbox before `SaveChanges`; cache invalidation after it.
- Logs: `ILogger<T>` with message templates, no personal data or secrets.
- Frontend: generators, module boundaries, generated orval clients wrapped in React Query hooks (the one approved
  handwritten call is Web.Bff's `GET /api/jobs/overview`, which has no OpenAPI document: Constitution 8.3), i18n in
  Arabic and English, logical CSS properties, `<Can>` for show/hide only.
- Documents in `docs/` live in the folder of their kind (`plans/`, `status/`, `reference/`, `architecture/`,
  `reviews/…`, `knowledge-base/`); only the index `docs/README.md` sits in `docs/` itself (Constitution 12.4).
- Never weaken a test, analyzer, lint rule or security check to make a change pass. Never commit secrets.
- When the code and a document disagree, follow `docs/knowledge-base/README.md` §3: fix a wrong document of the area
  this PR changes here; fix a code defect here only if it is the task or small and in files you already change,
  otherwise record it as a known gap; keep an approved exception and write its evidence into the rule.
- Done = `dotnet build` + `dotnet test Company.sln`, `npm run typecheck && npm run lint && npm test && npm run build`
  pass, docs updated, real result reported.

## Implementation plans

Write implementation plans for this project in English so the implementing agent can follow them directly. Shape and
rules: [`docs/knowledge-base/11-WORKFLOW-AND-DEFINITION-OF-DONE.md`](docs/knowledge-base/11-WORKFLOW-AND-DEFINITION-OF-DONE.md) §4.

## Language

Code, comments, documentation, commit messages and plans are in English. Talk to the developer in the language they use.
