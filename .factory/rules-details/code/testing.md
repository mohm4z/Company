# Testing and quality gates

What must be tested, where tests live, and which automatic rules guard the architecture. Binding rules: Article 11 below.

---

## Article 11. Quality gates

11.1 The build has `TreatWarningsAsErrors`, nullable reference types on, and central package versions
(`Directory.Packages.props`). A warning is a failure; you MUST NOT suppress it to make the build pass without a written
reason next to the suppression.

11.2 Work is done only when CHECK passes locally: every command of Project values: Check commands
([«The gates (run before every commit you push)»](#1-the-gates-run-before-every-commit-you-push)).

11.3 Every feature ships with tests: domain/application tests for its rules, and a `<feature>.test.tsx` for its
screen. A bug fix ships with a test that failed before the fix.

11.4 You MUST NOT delete, skip or weaken a test or an architecture rule to make your change pass. If a rule is wrong,
change it by the lead's decision (`CLAUDE.md` «No enhancement without the lead's approval») in its own commit.

---
## 1. The gates (run before every commit you push)

The commands are Project values: Check commands. What each one covers:

| Command | Covers |
|---|---|
| `dotnet build Company.sln` | `TreatWarningsAsErrors`, nullable, `CA2254` |
| `dotnet test Company.sln` | unit, integration (non-Oracle), architecture, deploy-rule and contract tests |
| `dotnet run --project backend/Tools/ErrorCatalog -- check` | the error catalogs and the files generated from them, after a catalog changed (`ErrorCatalogTests` run the same check) |
| `npm run typecheck`, `npm test`, `npm run build` | the client's types, tests and build |
| `npm run lint` | ESLint (boundaries) and stylelint |

For one service while working: `dotnet test <Svc>.slnf`. Before pushing: the whole solution.

A change a user or a caller can observe is also run against the real services before it is reported done. A part
that was not run is reported as `UNVERIFIED` (`CLAUDE.md` «When rules conflict, and how a check that did not run is
reported»).

## 2. Backend test projects

| Project | Tests | Style |
|---|---|---|
| `<Svc>.Domain.Tests` | Aggregate rules, value objects, every error code | Pure, no mocks, no I/O |
| `<Svc>.Application.Tests` | Handlers: happy path, each failure, order of checks, nothing saved on failure, events/realtime queued, cache invalidated after save | In-memory fakes of the ports (repositories, `IUnitOfWork`, `IOutbox`), a manual `TimeProvider` for time |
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
- Tests are deterministic: time through a manual `TimeProvider`, ids through factories, no sleeps (use the
  existing test helpers that wait for a condition). Tests that depend on timing carry `[Trait("Category", "Timing")]`
  and run alone in CI.
- A test that needs Oracle must not silently pass without it: the CI report fails a project that skipped or ran nothing.
- A bug fix starts with a failing test.
- A test host reaches nothing outside the machine that the test did not start. A host that accepts test tokens sets
  `JwtBearerOptions.ConfigurationManager` to a `StaticConfigurationManager` with the test issuer and signing key (as
  `BB.Grpc.Tests`' `TestTokens` and Notification's `NotificationHost` do); setting `Configuration` alone in a
  post-configure is too late, and every call then looks up the fake authority (a slow DNS answer once held every test
  pod for 5 s, [README](README.md#known-gaps-between-the-rules-and-the-code) G17).

## 3. Architecture and deploy rules that already exist

Do not duplicate these in review; do not weaken them to pass.

| Test class (`backend/Tests/Solution.ArchitectureTests`) | Guards |
|---|---|
| `LayerDependencyTests` (per service) | Layer references, handlers only in Application, `DbContext` only in Infrastructure, other services only through `*.Contracts` |
| `ObservabilityRulesTests` | Every host uses `BB.Observability`; no own problem details/exception handler; Serilog/Elastic only in the building block |
| `IdempotencyRulesTests` | Every `Create*` / `Assign*` POST has `.WithIdempotency()`, except the endpoints in its `Exempt` list (one-time secrets: `CreatePartnerKey`, rule 7.3). It does not check `required` or `atomic` |
| `ErrorCatalogTests` | Every registered error catalog is valid (code format, category and kind, owner, no duplicate code or name, no number gap, English and Arabic messages with the same placeholders), every generated file (C#, TypeScript, message bundles, `ERROR-CATALOG.md`) is current, every `error-catalog.json` is registered in `backend/error-catalogs.json`, and that registry matches the owner table of rule 5.3, and the hosts' kind → status table (`ErrorProblems`) is the tool's. The tool itself: `backend/Tests/ErrorCatalog.Tests` |
| `ErrorRulesTests` | No numbered code is typed in C# outside the generated files and the catalog tool; no string factory `Error.<Kind>("…")`; no `new ErrorCode(` outside the generated files, `BB.Domain` and test projects; `Error` has no public constructor or factory and no public setter for its code, kind or name; no endpoint writes a problem or a bare error status by hand (`Results.Problem`, `TypedResults.Problem`, `new ProblemDetails`, `Results.NotFound()`, `Response.StatusCode = 4xx` …) outside `BB.Web`, `BB.Observability` and an allowlist whose every entry has a reason, still exists and, where it says so, builds its body with `ErrorProblems.Create`; no bare `catch` or `catch (Exception …)` without a `when (e is X or Y)` filter in `Services/`, `Platform/` and `BFF/` outside an allowlist with a count and a reason per file (`No_catch_all_in_services`) |
| `DocsLayoutTests` | Every document of `docs/` is in a category folder listed in `docs/README.md` (rule 12.4); only that index sits in `docs/`; no spaces in names; plans are `docs/plans/<NAME>-PLAN.md` |
| `EventContractTests` | For the projects in its `ContractAssemblies` list only: topic names versioned, samples exist and stay compatible, every consumed event has a sample. `Integration.Contracts` is not listed |
| `KafkaRulesTests`, `KafkaDeployRulesTests` | Kafka client settings, topics and `.dlq` twins as code, ACLs, consumer groups, replication |
| `GrpcRulesTests` | Only `BB.Grpc` makes channels; service callers required; no gateway route to gRPC; headless Service |
| `CachingRulesTests` | Who references Redis; Domain/Application see only `ICacheInvalidator` |
| `RealtimeRulesTests` | Only Notification references SignalR; Domain/Application see only the realtime port |
| `HangfireRulesTests` | Only the jobs projects reference Hangfire |
| `IntegrationRulesTests` | Connectors reference only the SDK; services reach Integration only through client and contracts |
| `DeployRulesTests`, `BffDeployRulesTests`, `MetricsDeployRulesTests` | ≥ 2 pods + PDB; gateway destinations; `company_*` / `integration_*` series in alerts and dashboard match instruments in code (observability.md «Metrics») |
| Startup guard `VerifyEveryEndpointRequiresAPermission()` (not a test) | In the hosts that call it (security-permissions.md «Authentication in a service»), every HTTP endpoint carries a permission, `.AllowAnonymous()` or `.RequireServiceCaller(...)`; checks presence, not correctness |

When you add a new kind of rule to these code rules, add a test like these in the same change whenever the rule can
be checked by code.

## 4. Frontend tests

See [frontend.md «Tests»](frontend.md#13-tests). Every page feature has `<feature>.test.tsx`; MSW mocks every
request; tests query by role and label; unhandled requests fail.

## 5. Other automatic checks

- `buf lint` / `buf breaking` for `.proto` files.
- promtool for alert rules.
- CI asserts images do not run as root.
- TypeScript strict mode; ESLint boundaries; stylelint logical properties and tokens.

## 6. Review checklist (what a reviewer, human or AI, checks)

- [ ] The change follows the reference slice for its kind of work (rule 1.1).
- [ ] Layers: no business rule in an endpoint, no EF in Application, no cross-service reference.
- [ ] Every endpoint: the protection of its caller ([rule 6.1](security-permissions.md#article-6-security-by-default));
      a business endpoint has a permission and no `.AllowAnonymous()`. OpenAPI description of each status, version on
      updates.
- [ ] Creates: `.WithIdempotency()` (none on a one-time secret response); `required` and `atomic` chosen on purpose
      ([backend.md «Concurrency, idempotency, consistency»](backend.md#8-concurrency-idempotency-consistency)).
- [ ] A new consumer: inbox, `AfterSaveAsync` for cache invalidation, and the literal group ACL for
      `Kafka:ConsumerGroupId` ([messaging-integration.md «Kafka topics»](messaging-integration.md#2-kafka-topics)); a new producer's contracts
      project enrolled in `EventContractTests`.
- [ ] A new worker: registered in Web.Bff `Jobs:Workers` ([background-jobs.md «Management API and screen»](background-jobs.md#4-management-api-and-screen)).
- [ ] Errors are `Result`s with codes from the owner's catalog (added with the tool, both messages written) and fields;
      no swallowed exceptions, no catch-all in a service (Article 5).
- [ ] One `SaveChanges`; events/realtime before it; cache invalidation after it.
- [ ] Event changes are additive or a new version, with a sample.
- [ ] Logs: templates, no personal data or secrets.
- [ ] Migrations included, safe for a rolling upgrade.
- [ ] Frontend: generated client, query keys, i18n in both languages, logical CSS, `<Can>` for actions, tests.
- [ ] Infra as code updated (topics, ACLs, routes, values, CI matrix) for anything new.
- [ ] Docs updated: root README tables, the service's docs, these code rules if a rule changed. Any disagreement
      between code and docs handled as [the index](README.md#when-the-code-and-a-rule-disagree) says.
- [ ] All gates of section 1 pass.
