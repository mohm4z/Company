# Documentation

Every document in `docs/` lives in the folder of its kind. Nothing but this index sits directly in `docs/`
([Constitution 12.4](knowledge-base/00-CONSTITUTION.md#article-12-changing-the-rules); enforced by
`Solution.ArchitectureTests/DocsLayoutTests.cs`).

| Folder | What goes there | Contents today |
|---|---|---|
| [`docs/knowledge-base/`](knowledge-base/README.md) | The binding engineering rules: the constitution, one file per layer, recipes | `00-CONSTITUTION.md` … `12-RECIPES.md` |
| [`docs/plans/`](plans/) | Design plans of a service, building block or infrastructure: decisions, phases, "as built" notes. One file per plan, named `<NAME>-PLAN.md` | Auth, Audit, Logging, Caching + realtime, Background jobs, Integration, Workflow |
| [`docs/status/`](status/) | Living status trackers: what is built, proven or open, point by point | [`WORKFLOW-STATUS.md`](status/WORKFLOW-STATUS.md) |
| [`docs/reference/`](reference/) | Standing operational references that are not a layer rule | [`METRICS.md`](reference/METRICS.md), [`EVENT-COMPATIBILITY.md`](reference/EVENT-COMPATIBILITY.md) |
| [`docs/architecture/`](architecture/) | Architecture diagrams (SVG); what each one covers is in [01-ARCHITECTURE.md](knowledge-base/01-ARCHITECTURE.md#1-the-system-in-one-picture) | `architecture-full.svg`, `architecture.svg` (historical), `auth-architecture.svg` |
| [`docs/reviews/readiness/`](reviews/readiness/) | Platform readiness reviews, one folder per round, and the fix reports of each round | `PLATFORM-CHALLENGES(.ar).md`, `round-1/` (the "Astra High" review round 1: review in Arabic and English, implementation plan), `workflow-round-1/` (the outside review of the Workflow service, round 1: brief, review, replies and the findings register), `ROUND2-FIXES.md`, `ROUND3-FIXES.md` |
| [`docs/reviews/pull-requests/`](reviews/pull-requests/) | Reviews of one pull request, named `PR-<number>-<SUBJECT>-REVIEW.md` | `PR-8-GENERIC-WORKFLOW-REVIEW.md`, `PR-9-BACKGROUND-JOBS-REVIEW.md` |

## Adding a document

1. Pick the folder of its kind from the table. A new kind of document is a decision: add its folder to this table, to
   `DocsLayoutTests.Categories` and to Constitution 12.4 in the same pull request.
2. Use upper-case names with hyphens (`<NAME>-PLAN.md`); no spaces in file or folder names. A translation sits next to
   its original with the language before the extension (`PLATFORM-CHALLENGES.ar.md`).
3. Link to other documents with relative links, and from code comments with the path from the repository root
   (`docs/plans/WORKFLOW-PLAN.md §5`).

Documents that belong to one service stay with that service (`backend/Platform/<Svc>/docs/`, for example Workflow's
`INTEGRATION-GUIDE.md`), not here.
