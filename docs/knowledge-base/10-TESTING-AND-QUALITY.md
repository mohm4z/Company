# 10. Testing and quality gates

What must be tested, where tests live, and which automatic rules guard the architecture. Binding article:
Constitution Article 11.

---

## 1. The gates (run before every commit you push)

```bash
# backend/
dotnet build Company.sln          # TreatWarningsAsErrors, nullable, CA2254
dotnet test Company.sln           # unit, integration (non-Oracle), architecture, deploy-rule, contract tests

# repository root, after changing an error catalog (ErrorCatalogTests run the same check)
dotnet run --project backend/Tools/ErrorCatalog -- check

# frontend/
npm run typecheck
npm run lint                      # ESLint (boundaries) + stylelint
npm test
npm run build
```

For one service while working: `dotnet test <Svc>.slnf`. Before pushing: the whole solution.

## 2. Backend test projects

| Project | Tests | Style |
|---|---|---|
| `<Svc>.Domain.Tests` | Aggregate rules, value objects, every error code | Pure, no mocks, no I/O |
| `<Svc>.Application.Tests` | Handlers: happy path, each failure, order of checks, nothing saved on failure, events/realtime queued, cache invalidated after save | In-memory fakes of the ports (repositories, `IUnitOfWork`, `IClock`, `IOutbox`) |
| `<Svc>.IntegrationTests` | Read stores, repositories, EF mapping, cache decorators, consumers on real Oracle / Redis | Oracle-backed tests use an `[OracleFact]` attribute that skips unless the project's connection variable (e.g. `COMPANY_ORACLE_TEST_CONNECTION`) is set; they run in the `backend-oracle` CI job. Redis through Testcontainers |
| `<Svc>.ArchitectureTests` | `LayerDependencyTests` (copy Sales'), service-specific boundaries | Reflection over compiled assemblies |
| `<Svc>.Worker.Tests` | Job wiring, input mapping, management API surface | Test host |
| `backend/Tests/Solution.ArchitectureTests` | Solution-wide rules (below) | Source and file scans |
| `backend/Tests/BB.*.Tests`, `Web.Bff.Tests` | Building blocks and gateway | |

Conventions:

- xUnit, `[Fact]` / `[Theory]`, method names as sentences with underscores
  (`Every_create_endpoint_takes_an_idempotency_key`, `Domain_references_only_the_domain_building_block`).
- One test class per subject (`CustomerTaxNumberTests`). Arrange / act / assert without comments that only name the
  sections.
- Tests are deterministic: time through a fake `IClock` / `TimeProvider`, ids through factories, no sleeps (use the
  existing test helpers that wait for a condition). Tests that depend on timing carry `[Trait("Category", "Timing")]`
  and run alone in CI.
- A test that needs Oracle must not silently pass without it: the CI report fails a project that skipped or ran nothing.
- A bug fix starts with a failing test.
- A test host reaches nothing outside the machine that the test did not start. A host that accepts test tokens sets
  `JwtBearerOptions.ConfigurationManager` to a `StaticConfigurationManager` with the test issuer and signing key (as
  `BB.Grpc.Tests`' `TestTokens` and Notification's `NotificationHost` do); setting `Configuration` alone in a
  post-configure is too late, and every call then looks up the fake authority (a slow DNS answer once held every test
  pod for 5 s, [README](README.md) G17).

## 3. Architecture and deploy rules that already exist

Do not duplicate these in review; do not weaken them to pass.

| Test class (`backend/Tests/Solution.ArchitectureTests`) | Guards |
|---|---|
| `LayerDependencyTests` (per service) | Layer references, handlers only in Application, `DbContext` only in Infrastructure, other services only through `*.Contracts` |
| `ObservabilityRulesTests` | Every host uses `BB.Observability`; no own problem details/exception handler; Serilog/Elastic only in the building block |
| `IdempotencyRulesTests` | Every `Create*` / `Assign*` POST has `.WithIdempotency()`, except the endpoints in its `Exempt` list (one-time secrets: `CreatePartnerKey`, Constitution 7.3). It does not check `required` or `atomic` |
| `ErrorCatalogTests` | Every registered error catalog is valid (code format, category and kind, owner, no duplicate code or name, no number gap, English and Arabic messages with the same placeholders), every generated file (C#, TypeScript, message bundles, `ERROR-CATALOG.md`) is current, every `error-catalog.json` is registered in `backend/error-catalogs.json`, and that registry matches the owner table of Constitution 5.3, and the hosts' kind → status table (`ErrorProblems`) is the tool's. The tool itself: `backend/Tests/ErrorCatalog.Tests` |
| `ErrorRulesTests` | No numbered code is typed in C# outside the generated files and the catalog tool; no string factory `Error.<Kind>("…")`; no `new ErrorCode(` outside the generated files, `BB.Domain` and test projects; `Error` has no public constructor or factory and no public setter for its code, kind or name; no endpoint writes a problem or a bare error status by hand (`Results.Problem`, `TypedResults.Problem`, `new ProblemDetails`, `Results.NotFound()`, `Response.StatusCode = 4xx` …) outside `BB.Web`, `BB.Observability` and an allowlist whose every entry has a reason, still exists and, where it says so, builds its body with `ErrorProblems.Create`; no bare `catch` or `catch (Exception …)` without a `when (e is X or Y)` filter in `Services/`, `Platform/` and `BFF/` outside an allowlist with a count and a reason per file (`No_catch_all_in_services`) |
| `DocsLayoutTests` | Every document of `docs/` is in a category folder listed in `docs/README.md` (Constitution 12.4); only that index sits in `docs/`; no spaces in names; plans are `docs/plans/<NAME>-PLAN.md` |
| `EventContractTests` | For the projects in its `ContractAssemblies` list only: topic names versioned, samples exist and stay compatible, every consumed event has a sample. `Integration.Contracts` is not listed (README §5 G15) |
| `KafkaRulesTests`, `KafkaDeployRulesTests` | Kafka client settings, topics and `.dlq` twins as code, ACLs, consumer groups, replication |
| `GrpcRulesTests` | Only `BB.Grpc` makes channels; service callers required; no gateway route to gRPC; headless Service |
| `CachingRulesTests` | Who references Redis; Domain/Application see only `ICacheInvalidator` |
| `RealtimeRulesTests` | Only Notification references SignalR; Domain/Application see only the realtime port |
| `HangfireRulesTests` | Only the jobs projects reference Hangfire |
| `IntegrationRulesTests` | Connectors reference only the SDK; services reach Integration only through client and contracts |
| `DeployRulesTests`, `BffDeployRulesTests`, `MetricsDeployRulesTests` | ≥ 2 pods + PDB; gateway destinations; `company_*` / `integration_*` series in alerts and dashboard match instruments in code (07 §5) |
| Startup guard `VerifyEveryEndpointRequiresAPermission()` (not a test) | In the hosts that call it (04 §2), every HTTP endpoint carries a permission, `.AllowAnonymous()` or `.RequireServiceCaller(...)`; checks presence, not correctness |

When you add a new kind of rule to the knowledge base, add a test like these in the same change whenever the rule can
be checked by code.

## 4. Frontend tests

See [06-FRONTEND.md §13](06-FRONTEND.md#13-tests). Every page feature has `<feature>.test.tsx`; MSW mocks every
request; tests query by role and label; unhandled requests fail.

## 5. Other automatic checks

- `buf lint` / `buf breaking` for `.proto` files.
- promtool for alert rules.
- CI asserts images do not run as root.
- TypeScript strict mode; ESLint boundaries; stylelint logical properties and tokens.

## 6. Review checklist (what a reviewer, human or AI, checks)

- [ ] The change follows the reference slice for its kind of work (Constitution 1.1).
- [ ] Layers: no business rule in an endpoint, no EF in Application, no cross-service reference.
- [ ] Every endpoint: the protection of its caller ([Constitution 6.1](00-CONSTITUTION.md#article-6-security-by-default));
      a business endpoint has a permission and no `.AllowAnonymous()`. OpenAPI description of each status, version on
      updates.
- [ ] Creates: `.WithIdempotency()` (none on a one-time secret response); `required` and `atomic` chosen on purpose
      ([02 §8](02-BACKEND.md#8-concurrency-idempotency-consistency)).
- [ ] A new consumer: inbox, `AfterSaveAsync` for cache invalidation, and the literal group ACL for
      `Kafka:ConsumerGroupId` ([05 §2](05-MESSAGING-AND-INTEGRATION.md#2-kafka-topics)); a new producer's contracts
      project enrolled in `EventContractTests`.
- [ ] A new worker: registered in Web.Bff `Jobs:Workers` ([08 §4](08-BACKGROUND-JOBS.md#4-management-api-and-screen)).
- [ ] Errors are `Result`s with codes from the owner's catalog (added with the tool, both messages written) and fields;
      no swallowed exceptions, no catch-all in a service (Constitution Article 5).
- [ ] One `SaveChanges`; events/realtime before it; cache invalidation after it.
- [ ] Event changes are additive or a new version, with a sample.
- [ ] Logs: templates, no personal data or secrets.
- [ ] Migrations included, safe for a rolling upgrade.
- [ ] Frontend: generated client, query keys, i18n in both languages, logical CSS, `<Can>` for actions, tests.
- [ ] Infra as code updated (topics, ACLs, routes, values, CI matrix) for anything new.
- [ ] Docs updated: root README tables, the service's docs, this knowledge base if a rule changed. Any disagreement
      between code and docs handled by [README §3](README.md#3-order-of-authority-and-resolving-conflicts).
- [ ] All gates of §1 pass.
