# Code rule details of this codebase

How the code of Company is written, area by area: the concrete form, in this codebase, of the sections of
`.claude/rules/code-rules.md`. That file and `CLAUDE.md` are the binding rules, cited by section name; where a file
here differs from them, they win and the file is corrected in the same change. The project's values (stack, layout,
limits, branches, checks) are `.factory/PROJECT-VALUES.md`; these files point to a value, they do not restate it.

Each file opens with its binding rules, numbered `N.M` under an «Article N» heading and written with **MUST**,
**MUST NOT**, **SHOULD** and **MAY** as RFC 2119 defines them. "Enforced by" names the test, build setting or lint
rule that fails when the rule is broken; a rule with none is enforced by review. After the rules come the numbered
sections that say how the work is done. How a rule or a section is cited: «How a rule here is cited» below.

Before writing or reviewing code of an area, read its file, then open the reference named in
[rule 1.1](architecture.md#article-1-one-way-of-doing-each-thing) and copy its shape.

## One file per area

| Area | File | Binding rules | Sections of `code-rules.md` it applies |
|---|---|---|---|
| The system, services, ports, the stack, where documents live | [architecture.md](architecture.md) | Articles 1, 2, 12 | «One approach, never two», «Where a file lives» |
| Backend: skeleton, naming, domain, handlers, endpoints, concurrency, idempotency | [backend.md](backend.md) | Article 4 | «Where a file lives», «One type per file», «Code quality standard», «Logic lives in the logic layer only», «A request happens more than once» |
| Errors: codes, the catalog tool, status, Problem Details, exceptions | [errors.md](errors.md) | Article 5 | «Errors», «API responses» |
| Data: schema, `DbContext`, mapping, reads, migrations, cache, audit | [data-persistence.md](data-persistence.md) | Article 7 | «Database schema», «Reference data is seeded», «Caching», «Technical logs and business audit are two things» |
| Security: authentication, permissions, the gateway, secrets | [security-permissions.md](security-permissions.md) | Article 6 | «The authority split», «The screen offers exactly what the server accepts», «Business decisions are data, not code», «Settings» |
| Messaging: Kafka, events, outbox and inbox, realtime, gRPC, third parties | [messaging-integration.md](messaging-integration.md) | Article 3 | «Real-time, background jobs, search and messaging», «No simulation in the code», «An integration and its mock move together» |
| Frontend: folders, imports, API hooks, forms, UI, i18n, styles, tests | [frontend.md](frontend.md) | Article 8 | «Reuse is proved, and data access has one home», «Support matrix and accessibility», «The screen offers exactly what the server accepts» |
| Observability: logs, error ids, traces, metrics, health | [observability.md](observability.md) | Article 9 | «Technical logs and business audit are two things» |
| Background jobs: workers, job rules, the management API and screen | [background-jobs.md](background-jobs.md) | (rules 3.5, 7.x, 10.3) | «Real-time, background jobs, search and messaging», «A request happens more than once» |
| Deployment: images, ports, Helm, configuration, infrastructure as code, the checks | [deploy-config.md](deploy-config.md) | Article 10 | «Built once, configured per environment» |
| Tests: the gates, test projects, the guard tests, the review checklist | [testing.md](testing.md) | Article 11 | «Code quality standard», «The service graph» |

## Recipes

Step-by-step for common work; each names the sections it relies on. Paths use `<Svc>` (PascalCase service), `<svc>`
(lower case), `<Aggregate>` / `<Aggregates>`.

| Work | Recipe |
|---|---|
| A new business feature (CRUD) in an existing service | [A](recipes/a-business-feature.md) |
| A new business service | [B](recipes/b-business-service.md) |
| Sharing data between two services | [C](recipes/c-share-data.md) |
| A synchronous gRPC call between services | [D](recipes/d-grpc-call.md) |
| Calling a third party | [E](recipes/e-third-party.md) |
| A new permission | [F](recipes/f-permission.md) |
| A new event | [G](recipes/g-event.md) |
| A new background job | [H](recipes/h-background-job.md) |
| A new screen on an existing API | [I](recipes/i-screen.md) |
| A new setting | [J](recipes/j-setting.md) |
| A new metric, alert or dashboard panel | [K](recipes/k-metric-alert.md) |
| Using the Workflow engine from a service (start a case, human tasks, workflow jobs or events) | [L](recipes/l-workflow-engine.md), then [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](../../../backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md) |
| A new error code, retiring one, a new owner of codes | [M](recipes/m-error-code.md) |

## Folder rule files

A folder whose code has rules of its own carries a `CLAUDE.md` with the short form of those rules. Claude Code loads it
only when work enters that folder, so a folder's rules are in front of the agent there and nowhere else. Today:
[`backend/CLAUDE.md`](../../../backend/CLAUDE.md) and [`frontend/CLAUDE.md`](../../../frontend/CLAUDE.md).

- The folder file holds the short form only, each line naming its rule or section here. The full rule stays in the
  area file; where the two differ, the area file wins and the folder file is corrected in the same change.
- A rule that changes here changes in the folder file of its area in the same change.
- A new folder file is the lead's decision.

## How a rule here is cited

- A rule of an area file: `rule N.M`; in a code comment, `Code rule N.M`, so a search finds every place that relies on it.
- A section of an area file: the file and the section's heading, `errors.md «<heading>»`. The number that opens a heading
  orders the file; it is not the citation. Never by a section-sign number: the kit's text check
  (`tests/engine/test_kit_text.py`) fails on the section sign in any file under `.factory/rules-details/`, this folder
  included.
- A section of `CLAUDE.md` or `code-rules.md`: by its name, as `CLAUDE.md` says; never by a number.
- A numbered section of a design plan under `docs/plans/` is not a rule: it is named as the plan numbers it,
  `WORKFLOW-PLAN.md` section 5.11.

## When the code and a rule disagree

Which rule is intended when two rules disagree is `CLAUDE.md` «When rules conflict…». When a rule and the **code**
disagree, never silently follow either side: decide which of three cases it is and act as the table says.

| Case | How you know | What you do |
|---|---|---|
| **The rule's text is wrong** | The code is intended: it is the reference slice, it is held by a test, or a plan decision describes it | Correct the text in the current change when it is in the area the change touches, together with every copy of it (recipes, checklists, diagrams). A wrong text outside that area, found in passing, is registered (`CLAUDE.md` «Every task is registered first») |
| **The code is wrong** (an implementation defect) | A rule that is still intended is broken, and no exception evidence exists | Never change the rule to match the code. If the fix is the task, fix it with a test that failed before; otherwise it is a finding, registered |
| **An approved exception** | There is written evidence: a numbered decision or section of a plan (`docs/plans/*-PLAN.md` D18, `WORKFLOW-PLAN.md` section 5.11), an exemption with its reason in an enforcing test (`IdempotencyRulesTests.Exempt`), a row of Project values: Accepted risks, or a code comment that cites one of these | Keep the code. Write the exception, with its evidence, into the rule it departs from, so nobody "fixes" it. Without such evidence it is not an exception: treat it as a defect |

When you cannot tell which case it is, stop and ask the lead.

## Where the rules come from

The design plans hold the history and the reasons; their "As built" notes describe the code. A plan is
`docs/plans/<NAME>-PLAN.md`, in English: a numbered decisions table with reasons, where it starts from, architecture,
data model, messaging, security, phases with deliverables and "done when", then an **As built** note per phase and a
**Still open** list.

| Topic | Source documents |
|---|---|
| Sign-in, permissions | [AUTH-PLAN.md](../../../docs/plans/AUTH-PLAN.md) |
| Audit trail | [AUDIT-PLAN.md](../../../docs/plans/AUDIT-PLAN.md) |
| Logs, error id | [LOGGING-PLAN.md](../../../docs/plans/LOGGING-PLAN.md) |
| Error codes, HTTP status, Problem Details, exception handling | [ERROR-HANDLING-PLAN.md](../../../docs/plans/ERROR-HANDLING-PLAN.md), [ERROR-CATALOG.md](../../../docs/reference/ERROR-CATALOG.md) |
| Cache, realtime, many pods | [CACHING-REALTIME-PLAN.md](../../../docs/plans/CACHING-REALTIME-PLAN.md) |
| Metrics, alerts | [METRICS.md](../../../docs/reference/METRICS.md) |
| Event changes | [EVENT-COMPATIBILITY.md](../../../docs/reference/EVENT-COMPATIBILITY.md) |
| Background jobs | [BACKGROUND-JOBS-PLAN.md](../../../docs/plans/BACKGROUND-JOBS-PLAN.md) |
| Third parties, the gRPC standard | [INTEGRATION-PLAN.md](../../../docs/plans/INTEGRATION-PLAN.md) |
| Workflow engine: contributing to the engine | [WORKFLOW-PLAN.md](../../../docs/plans/WORKFLOW-PLAN.md), [WORKFLOW-STATUS.md](../../../docs/status/WORKFLOW-STATUS.md) |
| Workflow engine: integrating a feature with it | [`backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md`](../../../backend/Platform/Workflow/docs/INTEGRATION-GUIDE.md), [Recipe L](recipes/l-workflow-engine.md), [WORKFLOW-STATUS.md](../../../docs/status/WORKFLOW-STATUS.md) |
| Production readiness | [ROUND2-FIXES.md](../../../docs/reviews/readiness/ROUND2-FIXES.md), [ROUND3-FIXES.md](../../../docs/reviews/readiness/ROUND3-FIXES.md), [PLATFORM-CHALLENGES.md](../../../docs/reviews/readiness/PLATFORM-CHALLENGES.md) |

## Commit messages

English, sentence case, imperative or descriptive, no conventional-commit prefix; start with the area when it helps
(`CI: run the gRPC timing tests alone`). The body says **why**, in short bullets, and names the plan section or the
finding it implements. One logical change per commit; the build and the tests pass at every commit pushed.

## Known gaps between the rules and the code

Found while writing and reviewing the knowledge base these files came from (2026-12-12, `main` at `1fc55c0`). They are
not new rules. Under «When the code and a rule disagree» every row is either an implementation defect (**code**) or a
wrong document (**doc**); approved exceptions are not listed here but in the rule they depart from. Fix each row in its
own pull request and remove the row there.

| # | Kind | Gap | Rule |
|---|---|---|---|
| G1 | doc | The Helm values comments and the chart README name the Redis secret keys `Redis__Configuration` / `Redis__Password`; the code (`BB.Redis/RedisOptions.cs`) and HOW-TO-RUN use `Redis__Environment`, `Redis__Cache__ConnectionString`, `Redis__Coordination__ConnectionString` | deploy-config.md «Configuration» |
| G2 | code | The CI `images` matrix does not build `integration-api`, `integration-worker`, `integration-gateway` | deploy-config.md «CI (.github/workflows/ci.yml)» |
| G3 | code | `Sales/deploy/Dockerfile` exposes only 8080 although Sales serves gRPC on 8081 (Integration's exposes both) | deploy-config.md «Images» |
| G4 | doc | The chart README's service table omits the three `integration-*` releases | deploy-config.md «Checklist: a new deployable» |
| G5 | code | No `helm lint` / `helm template` step in CI | deploy-config.md «Helm: one chart for everything» |
| G6 | code | No test checks that `appsettings.json` files carry no secret values (all of them are clean today) | frontend.md «Configuration and security», deploy-config.md «Configuration» |
| G7 | code | `npm run generate:feature -- <m> <f> action` creates no test file; `integrations/features/catalog` has no test | frontend.md «Tests» |
| G8 | code | `useCustomersQuery` ignores the `staleTime` returned by `useRealtimeTopic` (`useWarehousesQuery` uses it) | frontend.md «Realtime» |
| G10 | code | `frontend/eslint.config.js` names `src/shared/auth/crypto.ts`, which does not exist | frontend.md «Import boundaries (ESLint boundaries, default: disallow)» |
| G12 | code | `Sales.Contracts/Topics.cs` is an empty non-static placeholder with a TODO (Inventory's is `static class` with constants) | messaging-integration.md «Kafka topics» |
| G14 | code | Payments is a scaffold with no Helm values file | deploy-config.md «Checklist: a new deployable» |
| G15 | code | `EventContractTests.ContractAssemblies` does not list `Integration.Contracts`, and that project has no `Samples/`: the baseline-sample compatibility rule does not cover `integration.requests.v1`, `integration.results.<caller>.v1` or `integration.inbound.<capability>.v1`. Today they are checked only by `Platform.Integration.Client.Tests` (`AsyncClientTests`, `InboundClientTests`) and the live tests | messaging-integration.md «Events (the contract)» |
| G16 | code | Identity.Api does not call `VerifyEveryEndpointRequiresAPermission()`: its `/users` endpoints are protected, but its `/account/*` and `/connect/*` endpoints carry no `.AllowAnonymous()` marker, so a new unprotected endpoint there would not stop the start. Notification.Api, Web.Bff and Integration.Gateway do not call it either (their endpoints are covered by the policies of rule 6.1) | security-permissions.md «Authentication in a service» |
| G17 | code | Flaky tests still open, with no code change behind them: `frontend/src/modules/jobs/features/service-jobs/service-jobs.test.tsx` ("lists name, kind, schedule …") failed once in a full local `npm test` and passed alone and in the next full run; `BB.Observability.Tests.ElasticsearchUnavailableTests` (a 2 s limit in wall-clock time) failed once in a full local `dotnet test Company.sln` and passed alone. The others first listed here were fixed at the root in PR #14, and `BB.Grpc.Tests.ClientTests.Idempotent_calls_do_not_fail_when_a_pod_stops_under_load` by the gRPC client fix and then by the test pods' token settings (see below) | testing.md «Backend test projects» |
| G18 | doc | [WORKFLOW-STATUS.md](../../../docs/status/WORKFLOW-STATUS.md) row 40 says `openapi.json` has 39 paths; the published `backend/Platform/Workflow/docs/api/openapi.json` has 56 (the AsyncAPI counts, 5 topics and 34 messages, match) | architecture.md «Services, ports and ownership» |
| G20 | code | `BB.Grpc`'s `ClientErrorInterceptor` handles unary calls only: a failed **streaming** call gets no client-side error id or log line. No service uses a streaming call today ([ERROR-HANDLING-PLAN.md](../../../docs/plans/ERROR-HANDLING-PLAN.md) section 14) | rule 5.7, observability.md «Error id and the user's reference» |
| G21 | code | `ErrorCatalogTests.Catalogs_are_valid` finds a gap in an owner's numbers but cannot see that the **highest** number of a category was deleted from a catalog (the file keeps no history); review and git history cover it ([ERROR-HANDLING-PLAN.md](../../../docs/plans/ERROR-HANDLING-PLAN.md) section 14) | rule 5.2 |
| G22 | code | Audit, Authorization, Identity, Integration, Sales and Inventory declare their own `IClock` port with a `SystemClock` adapter, while the building blocks, Web.Bff, Notification and Workflow use .NET's `TimeProvider` (and Audit, Authorization, Integration and Sales use both): two ways to read the time, and an interface over what the platform gives. Move each service to `TimeProvider` (a manual `TimeProvider` in tests) and delete its `IClock` | `code-rules.md` «Code quality standard», «One approach, never two»; `design-and-reuse.md` «Code quality standard» |

Rows closed by the knowledge-base pull request (PR #13), under the same table: G9 (the hand-written `jobsOverview.ts` call is an approved
exception, [BACKGROUND-JOBS-PLAN.md](../../../docs/plans/BACKGROUND-JOBS-PLAN.md) section 14 J6, now written into
[frontend.md «Calling the backend»](frontend.md#5-calling-the-backend), and in rule 8.3 and `frontend/CLAUDE.md`), G11 (the root
README's Workflow rows and project status, which this PR already changes, now describe the built service and point to
WORKFLOW-STATUS) and G13 (`frontend/README.md`, a document this PR already changes, was corrected).

Closed by PR #14 (error handling): G19. The drop of the old `JOBS` segment in Workflow's
`20261211121421_Administration` migration now retries on `ORA-00054` until a 60 s deadline, like `COPY_TABLE_DEPENDENTS`
before it; that merged migration was changed under the exception written into [data-persistence.md «Migrations»](data-persistence.md#5-migrations).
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
([INTEGRATION-PLAN.md](../../../docs/plans/INTEGRATION-PLAN.md) section 5.2, I9). The test now runs 32 callers (before the fix it failed in each of 5
runs on Windows) with the same deadline and no failure allowed.

The same test failed again in CI after that fix (several `DEADLINE_EXCEEDED` at once, the test taking 5 s), and this
cause was in the test (2026-12-13): the three test pods, which run in one process, tried to discover the fake token
authority `http://identity.test/` on every call. `TestTokens.AcceptTestTokens` set `JwtBearerOptions.Configuration` in a
post-configure that runs after JwtBearer's own, which had already made a `ConfigurationManager` from the `Authority`.
Each lookup of `identity.test` failed in about a millisecond, but one that ran into the runner's 5 s resolver timeout held
every call on every pod until the callers' deadlines. Traces from a CI runner: the healthy pods answered nothing from
567 ms to 5.5 s, and the metadata requests started at 554–562 ms failed at 5,567 ms. The test pods now use a
`StaticConfigurationManager`, `ServerTests.No_authentication_scheme_of_a_test_pod_looks_up_the_authority` keeps it so,
and [testing.md «Backend test projects»](testing.md#2-backend-test-projects) has the rule. Proof: before the fix, a CI runner failed
the reproduction in all 105 iterations, and a Linux container whose DNS never answers failed 6 of the 28 Timing tests in
every run; after it, on a CI runner the Timing tests passed 20 runs in a row and the reproduction all 105 iterations, the Timing tests passed 30 of 30 runs in the container with the silent DNS (`main` failed 6 of 28 in each of 5 runs there), and 25 of 25 on Windows.

## Where these files came from

They were this repository's engineering knowledge base (`docs/knowledge-base/`, last at commit `a0b0f0e`), merged into the factory's layout on 2026-12-13: its Constitution's articles now open the file of their
area with their numbers unchanged, its layer files are the files above, its recipes are one file each. What it said
about how work is done (branches, pull requests, scope, the order of authority, rules for AI agents, its articles
1.3, 12.1 to 12.3 and 13) is not repeated here: `CLAUDE.md` and Project values hold it.
