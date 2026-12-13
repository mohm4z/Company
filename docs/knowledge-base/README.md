# Company AI knowledge base and engineering rules

This folder is the **single source of truth for how code is written in Company**: backend, frontend, data, security,
messaging, observability, jobs, deployment, testing and process. Every developer and every AI agent (Claude, Codex,
Copilot, Cursor or any other) follows it, so that the code written by many people and many models reads as if one team
wrote it.

- The rules are taken from the code as it is on `main`, from its reference slices, its architecture tests and its
  design plans. Each rule names the file that shows it and, where one exists, the test that enforces it.
- Written in English (like all code and documentation of the repository). Talk to the developer in their own language.
- [`AGENTS.md`](../../AGENTS.md) and [`CLAUDE.md`](../../CLAUDE.md) at the root point every AI tool here;
  [`backend/CLAUDE.md`](../../backend/CLAUDE.md) and [`frontend/CLAUDE.md`](../../frontend/CLAUDE.md) summarize the
  rules of their side and point back to this folder.

---

## 1. Files

| # | File | Read it when you |
|---|---|---|
| 00 | [CONSTITUTION](00-CONSTITUTION.md) | **Always, first.** The binding articles; it wins over everything else |
| 01 | [ARCHITECTURE](01-ARCHITECTURE.md) | add a service or a dependency, need the map, ports, ownership, communication standard, stack |
| 02 | [BACKEND](02-BACKEND.md) | write .NET code: service skeleton, naming, C# style, Domain, Application, Infrastructure, Api, `Program.cs` |
| 03 | [DATA-AND-PERSISTENCE](03-DATA-AND-PERSISTENCE.md) | touch Oracle, EF mappings, reads, migrations, transactions, caching, audit |
| 04 | [SECURITY-AND-PERMISSIONS](04-SECURITY-AND-PERMISSIONS.md) | add an endpoint or a permission, call another service, handle a secret |
| 05 | [MESSAGING-AND-INTEGRATION](05-MESSAGING-AND-INTEGRATION.md) | publish or consume Kafka events, push realtime, call gRPC, reach a third party |
| 06 | [FRONTEND](06-FRONTEND.md) | write React code: modules, features, API hooks, forms, UI, permissions, i18n/RTL, styles, tests |
| 07 | [OBSERVABILITY](07-OBSERVABILITY.md) | log, handle errors, add metrics, alerts, health checks |
| 08 | [BACKGROUND-JOBS](08-BACKGROUND-JOBS.md) | add scheduled or on-demand work |
| 09 | [DEPLOYMENT-AND-CONFIG](09-DEPLOYMENT-AND-CONFIG.md) | add a deployable or a setting, change Docker, Helm, Kafka-as-code, CI |
| 10 | [TESTING-AND-QUALITY](10-TESTING-AND-QUALITY.md) | write tests, review a change, need the list of enforced rules |
| 11 | [WORKFLOW-AND-DEFINITION-OF-DONE](11-WORKFLOW-AND-DEFINITION-OF-DONE.md) | branch, commit, plan, open a PR, decide whether you are done; AI agent protocol |
| 12 | [RECIPES](12-RECIPES.md) | need the ordered steps for a feature, a service, an event, a gRPC call, a job, a screen, an error code, a workflow integration |

Two different starting points:

| You are | Start at |
|---|---|
| **Contributing to this repository**: changing any code, configuration or document here | This folder, from [00-CONSTITUTION.md](00-CONSTITUTION.md), as §2 says |
| **Integrating a feature with the Workflow engine**: starting cases, working human tasks, handling workflow jobs or events | [Recipe L](12-RECIPES.md#recipe-l-using-the-workflow-engine-from-a-service), then [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](../../backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md), its `docs/api/openapi.json` and `asyncapi.json`, and [WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md) for what is proven |

## 2. How to use it

**An AI agent at the start of every task:**

1. Read [00-CONSTITUTION.md](00-CONSTITUTION.md).
2. Read the files of the table above that match the task (a full-stack feature: 02, 03, 04, 06, 12-A).
3. Open the reference slice named in Constitution Article 1.1 and copy its shape.
4. Follow [11 §7](11-WORKFLOW-AND-DEFINITION-OF-DONE.md#7-rules-for-ai-agents-in-addition-to-constitution-article-13)
   and finish with the [definition of done](11-WORKFLOW-AND-DEFINITION-OF-DONE.md#6-definition-of-done).

**A developer joining the team:** read 00, 01, then the layer you work on, then run the reference examples
(root [README](../../README.md#getting-started)).

**A reviewer:** [10 §6](10-TESTING-AND-QUALITY.md#6-review-checklist-what-a-reviewer-human-or-ai-checks).

```mermaid
flowchart TD
    C[00 Constitution<br/>binding articles] --> A[01 Architecture]
    A --> B[02 Backend]
    A --> F[06 Frontend]
    B --> D[03 Data & persistence]
    B --> S[04 Security & permissions]
    B --> M[05 Messaging & integration]
    B --> J[08 Background jobs]
    B --> O[07 Observability]
    F --> S
    D --> P[09 Deployment & config]
    M --> P
    O --> P
    P --> T[10 Testing & quality]
    T --> W[11 Workflow & done]
    W --> R[12 Recipes]
```

## 3. Order of authority and resolving conflicts

1. [00-CONSTITUTION.md](00-CONSTITUTION.md).
2. The other files of this folder.
3. The architecture, deploy-rule and contract tests (they enforce 1 and 2).
4. The design plans in `docs/plans/*-PLAN.md` (history and reasons; their "As built" notes describe the code). The
   other documents of `docs/` are sorted by kind; the map is [`docs/README.md`](../README.md).
5. `backend/README.md`, `frontend/README.md`, `HOW-TO-RUN.md`, `SCAFFOLD-REVIEW.md` (how to run and where things are).
6. Comments in the code.

The order says which **rule** is intended when two documents disagree. When a document and the **code** disagree,
decide which of three cases it is (Constitution 12.3) and act as the table says. Never silently follow either side.

| Case | How you know | What you do |
|---|---|---|
| **The document is wrong** | The code is intended: it is the reference slice, it is held by a test, or a plan decision describes it | Correct the document in the current pull request when that document is in the area the PR changes, together with every copy of the rule (agent files, layer guides, recipes, checklists, diagrams). A wrong document outside that area, found in passing, becomes a row of §5 |
| **The code is wrong** (an implementation defect) | A rule that is still intended is broken, and no exception evidence exists | Never change the rule to match the code. If the fix is the task, or small and inside the files the PR already changes, fix it here with a test that failed before. Otherwise add a row to §5 in this PR and fix it in its own PR |
| **An approved exception** | There is written evidence: a numbered decision or section of a plan (`docs/plans/*-PLAN.md` D18, `WORKFLOW-PLAN.md` §5.11), an exemption with its reason in an enforcing test (`IdempotencyRulesTests.Exempt`), or a code comment that cites one of these | Keep the code. Write the exception, with its evidence, into the rule it departs from, so nobody "fixes" it. Without such evidence it is not an exception: treat it as a defect |

When you cannot tell which case it is, stop, say so in the PR and ask the maintainer.

## 4. Where the rules come from

| Topic | Source documents |
|---|---|
| Sign-in, permissions | [AUTH-PLAN.md](../plans/AUTH-PLAN.md) |
| Audit trail | [AUDIT-PLAN.md](../plans/AUDIT-PLAN.md) |
| Logs, error id | [LOGGING-PLAN.md](../plans/LOGGING-PLAN.md) |
| Error codes, HTTP status, Problem Details, exception handling | [ERROR-HANDLING-PLAN.md](../plans/ERROR-HANDLING-PLAN.md), [ERROR-CATALOG.md](../reference/ERROR-CATALOG.md) |
| Cache, realtime, many pods | [CACHING-REALTIME-PLAN.md](../plans/CACHING-REALTIME-PLAN.md) |
| Metrics, alerts | [METRICS.md](../reference/METRICS.md) |
| Event changes | [EVENT-COMPATIBILITY.md](../reference/EVENT-COMPATIBILITY.md) |
| Background jobs | [BACKGROUND-JOBS-PLAN.md](../plans/BACKGROUND-JOBS-PLAN.md) |
| Third parties, gRPC standard | [INTEGRATION-PLAN.md](../plans/INTEGRATION-PLAN.md) |
| Workflow engine: contributing to the engine | [WORKFLOW-PLAN.md](../plans/WORKFLOW-PLAN.md), [WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md) |
| Workflow engine: integrating a feature with it | [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](../../backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md), [Recipe L](12-RECIPES.md#recipe-l-using-the-workflow-engine-from-a-service), [WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md) |
| Production readiness | [ROUND2-FIXES.md](../reviews/readiness/ROUND2-FIXES.md), [ROUND3-FIXES.md](../reviews/readiness/ROUND3-FIXES.md), [PLATFORM-CHALLENGES.md](../reviews/readiness/PLATFORM-CHALLENGES.md) |

## 5. Known gaps between the rules and the code

Found while writing and reviewing this knowledge base (2026-12-12, `main` at `1fc55c0`). They are not new rules. Under
§3 every row is either an implementation defect (**code**) or a wrong document outside the area of this knowledge-base
PR (**doc**); approved exceptions are not listed here but in the rule they depart from. Fix each row in its own pull
request and remove the row there.

| # | Kind | Gap | Rule |
|---|---|---|---|
| G1 | doc | The Helm values comments and the chart README name the Redis secret keys `Redis__Configuration` / `Redis__Password`; the code (`BB.Redis/RedisOptions.cs`) and HOW-TO-RUN use `Redis__Environment`, `Redis__Cache__ConnectionString`, `Redis__Coordination__ConnectionString` | 09 §4 |
| G2 | code | The CI `images` matrix does not build `integration-api`, `integration-worker`, `integration-gateway` | 09 §7 |
| G3 | code | `Sales/deploy/Dockerfile` exposes only 8080 although Sales serves gRPC on 8081 (Integration's exposes both) | 09 §1 |
| G4 | doc | The chart README's service table omits the three `integration-*` releases | 09 §8 |
| G5 | code | No `helm lint` / `helm template` step in CI | 09 §3 |
| G6 | code | No test checks that `appsettings.json` files carry no secret values (all of them are clean today) | 06 §12, 09 §4 |
| G7 | code | `npm run generate:feature -- <m> <f> action` creates no test file; `integrations/features/catalog` has no test | 06 §13 |
| G8 | code | `useCustomersQuery` ignores the `staleTime` returned by `useRealtimeTopic` (`useWarehousesQuery` uses it) | 06 §6 |
| G10 | code | `frontend/eslint.config.js` names `src/shared/auth/crypto.ts`, which does not exist | 06 §4 |
| G12 | code | `Sales.Contracts/Topics.cs` is an empty non-static placeholder with a TODO (Inventory's is `static class` with constants) | 05 §2 |
| G14 | code | Payments is a scaffold with no Helm values file | 09 §8 |
| G15 | code | `EventContractTests.ContractAssemblies` does not list `Integration.Contracts`, and that project has no `Samples/`: the baseline-sample compatibility rule does not cover `integration.requests.v1`, `integration.results.<caller>.v1` or `integration.inbound.<capability>.v1`. Today they are checked only by `Platform.Integration.Client.Tests` (`AsyncClientTests`, `InboundClientTests`) and the live tests | 05 §3 |
| G16 | code | Identity.Api does not call `VerifyEveryEndpointRequiresAPermission()`: its `/users` endpoints are protected, but its `/account/*` and `/connect/*` endpoints carry no `.AllowAnonymous()` marker, so a new unprotected endpoint there would not stop the start. Notification.Api, Web.Bff and Integration.Gateway do not call it either (their endpoints are covered by the policies of Constitution 6.1) | 04 §2 |
| G17 | code | Flaky tests still open, with no code change behind them: `frontend/src/modules/jobs/features/service-jobs/service-jobs.test.tsx` ("lists name, kind, schedule …") failed once in a full local `npm test` and passed alone and in the next full run; `BB.Observability.Tests.ElasticsearchUnavailableTests` (a 2 s limit in wall-clock time) failed once in a full local `dotnet test Company.sln` and passed alone. The others first listed here were fixed at the root in PR #14, and `BB.Grpc.Tests.ClientTests.Idempotent_calls_do_not_fail_when_a_pod_stops_under_load` by the gRPC client fix and then by the test pods' token settings (see below) | 10 §2 |
| G18 | doc | [WORKFLOW-STATUS.md](../status/WORKFLOW-STATUS.md) row 40 says `openapi.json` has 39 paths; the published `backend/Platform/Workflow/docs/api/openapi.json` has 56 (the AsyncAPI counts, 5 topics and 34 messages, match) | 01 §3 |

| G20 | code | `BB.Grpc`'s `ClientErrorInterceptor` handles unary calls only: a failed **streaming** call gets no client-side error id or log line. No service uses a streaming call today ([ERROR-HANDLING-PLAN.md](../plans/ERROR-HANDLING-PLAN.md) §14) | Constitution 5.7, 07 §3 |
| G21 | code | `ErrorCatalogTests.Catalogs_are_valid` finds a gap in an owner's numbers but cannot see that the **highest** number of a category was deleted from a catalog (the file keeps no history); review and git history cover it ([ERROR-HANDLING-PLAN.md](../plans/ERROR-HANDLING-PLAN.md) §14) | Constitution 5.2 |

Rows closed by applying §3 in this knowledge-base PR: G9 (the hand-written `jobsOverview.ts` call is an approved
exception, [BACKGROUND-JOBS-PLAN.md](../plans/BACKGROUND-JOBS-PLAN.md) §14 J6, now written into
[06 §5](06-FRONTEND.md#5-calling-the-backend), and in Constitution 8.3 and `frontend/CLAUDE.md`), G11 (the root
README's Workflow rows and project status, which this PR already changes, now describe the built service and point to
WORKFLOW-STATUS) and G13 (`frontend/README.md`, a document this PR already changes, was corrected).

Closed by PR #14 (error handling): G19. The drop of the old `JOBS` segment in Workflow's
`20261211121421_Administration` migration now retries on `ORA-00054` until a 60 s deadline, like `COPY_TABLE_DEPENDENTS`
before it; that merged migration was changed under the exception written into [03 §5](03-DATA-AND-PERSISTENCE.md#5-migrations).
The same PR fixed the flaky tests of G17 that had a cause in the test, each proven under CPU load:
- `BB.Caching.Tests` `RedisRecoversTests`, `TwoHostsTests`: the pods were compared before they had connected to Redis
  (BB.Redis connects with `abortConnect=false`, so a host finishes starting first); both now wait for
  `CacheHost.WaitUntilReadyAsync` (connected on both roles and subscribed to the backplane).
- `BB.Caching.Tests.RedisDownTests`: memory copies lived 300 ms while each write waited for the unreachable L2; only the
  fail-safe test keeps short lifetimes, on its own host.
- `Audit.IntegrationTests.RetentionJobTests`: the test polled the shared in-memory SQLite connection while the job used
  it on another thread (`database is locked`, swallowed by the job); it now waits for the job's run to end.
- `Web.Bff.Tests` `JobsOverviewTests`: the per-worker deadline was a real `CancelAfter`; `JobsOverviewService` now takes
  `TimeProvider` and the tests move a manual clock.
- `Web.Bff.Tests` `RateLimitPartitionTests`, `ForwardedHeadersTests`: the rate limiter dropped a partition idle for
  10 s on the system clock; the hosts now use a manual clock and an hour-long window.

Fixed at the root in the gRPC client (2026-12-13): `BB.Grpc.Tests.ClientTests.Idempotent_calls_do_not_fail_when_a_pod_stops_under_load`,
which still failed now and then in CI after it was moved to run alone (several `DEADLINE_EXCEEDED` at once, or one
`UNAVAILABLE`). It was not CPU starvation: traces of failing runs showed that a stopping pod stays Ready in
Grpc.Net.Client while its old connection drains, so calls kept going to it; they queued for a new connection behind one
connect attempt at a time (the k-th waited k connect timeouts), and a retry could land on the same pod.
`ConnectTimeoutHandler` now bounds a call's wait for a connection by the connect timeout, and
`SkipRefusingRoundRobinBalancer` skips a pod after a refused connection until it has connected again
([INTEGRATION-PLAN.md](../plans/INTEGRATION-PLAN.md) §5.2, I9). The test now runs 32 callers (before the fix it failed in each of 5
runs on Windows) with the same deadline and no failure allowed.

The same test failed again in CI after that fix (several `DEADLINE_EXCEEDED` at once, the test taking 5 s), and this
cause was in the test (2026-12-13): the three test pods, which run in one process, tried to discover the fake token
authority `http://identity.test/` on every call. `TestTokens.AcceptTestTokens` set `JwtBearerOptions.Configuration` in a
post-configure that runs after JwtBearer's own, which had already made a `ConfigurationManager` from the `Authority`.
Each lookup of `identity.test` failed in about a millisecond, but one that ran into the runner's 5 s resolver timeout held
every call on every pod until the callers' deadlines. Traces from a CI runner: the healthy pods answered nothing from
567 ms to 5.5 s, and the metadata requests started at 554–562 ms failed at 5,567 ms. The test pods now use a
`StaticConfigurationManager`, `ServerTests.No_authentication_scheme_of_a_test_pod_looks_up_the_authority` keeps it so,
and [10 §2](10-TESTING-AND-QUALITY.md#2-backend-test-projects) has the rule. Proof: before the fix, a CI runner failed
the reproduction in all 105 iterations, and a Linux container whose DNS never answers failed 6 of the 28 Timing tests in
every run; after it, on a CI runner the Timing tests passed 20 runs in a row and the reproduction all 105 iterations, the Timing tests passed 30 of 30 runs in the container with the silent DNS (`main` failed 6 of 28 in each of 5 runs there), and 25 of 25 on Windows.
