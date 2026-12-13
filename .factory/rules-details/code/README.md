# Code rule details of this codebase

How the code of Company is written, area by area: the concrete form, in this codebase, of the sections of
`.claude/rules/code-rules.md`. That file and `CLAUDE.md` are the binding rules, cited by section name; where a file
here differs from them, they win and the file is corrected in the same change. The project's values (stack, layout,
limits, branches, checks) are `docs/PROJECT-VALUES.md`; these files point to a value, they do not restate it.

Each file opens with its binding rules, numbered `N.M` under an «Article N» heading and written with **MUST**,
**MUST NOT**, **SHOULD** and **MAY** as RFC 2119 defines them. "Enforced by" names the test, build setting or lint
rule that fails when the rule is broken; a rule with none is enforced by review. After the rules come the numbered
sections that say how the work is done. A rule is cited as `rule 5.3` (in code comments: `Code rule 5.3`), a section
as `backend.md §8`.

Before writing or reviewing code of an area, read its file, then open the reference named in
[rule 1.1](architecture.md#article-1-one-way-of-doing-each-thing) and copy its shape.

## Files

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

## When the code and a rule disagree

Which rule is intended when two rules disagree is `CLAUDE.md` «When rules conflict…». When a rule and the **code**
disagree, never silently follow either side: decide which of three cases it is and act as the table says.

| Case | How you know | What you do |
|---|---|---|
| **The rule's text is wrong** | The code is intended: it is the reference slice, it is held by a test, or a plan decision describes it | Correct the text in the current change when it is in the area the change touches, together with every copy of it (recipes, checklists, diagrams). A wrong text outside that area, found in passing, is registered (`CLAUDE.md` «Every task is registered first») |
| **The code is wrong** (an implementation defect) | A rule that is still intended is broken, and no exception evidence exists | Never change the rule to match the code. If the fix is the task, fix it with a test that failed before; otherwise it is a finding, registered |
| **An approved exception** | There is written evidence: a numbered decision or section of a plan (`docs/plans/*-PLAN.md` D18, `WORKFLOW-PLAN.md` §5.11), an exemption with its reason in an enforcing test (`IdempotencyRulesTests.Exempt`), a row of Project values: Accepted risks, or a code comment that cites one of these | Keep the code. Write the exception, with its evidence, into the rule it departs from, so nobody "fixes" it. Without such evidence it is not an exception: treat it as a defect |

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

## Where these files came from

They were this repository's engineering knowledge base (`docs/knowledge-base/`, last at commit `a0b0f0e`), merged into the factory's layout on 2026-12-13: its Constitution's articles now open the file of their
area with their numbers unchanged, its layer files are the files above, its recipes are one file each. What it said
about how work is done (branches, pull requests, scope, the order of authority, rules for AI agents, its articles
1.3, 12.1 to 12.3 and 13) is not repeated here: `CLAUDE.md` and Project values hold it.
