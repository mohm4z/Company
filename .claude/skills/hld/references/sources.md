# Where each fact lives — the source map for the hld and lld skills

Paths are from the repository root. «Register» means Azure Boards through `tools/Boards`: gathering reads it
(`show <id>`); registering a finding is a separate step under `CLAUDE.md` «Every task is registered first». When a file
named here has moved, `scripts/check_refs.py` run on this file says so — fix the map in the same change.

**Never opened by these skills or the workers they brief**: `appsettings*.json`, `*.lic`, `.env*`,
the Postman settings file under tools/postman (not tracked), certificates and keys. A setting is named by its key from `SettingKeys`, never by
its value.

## Platform and modules (HLD §1, §5, §6)

| Fact | Where |
|---|---|
| the layers, the projects, what each holds and never holds | `docs/ARCHITECTURE.md` «Layers» |
| the modular-monolith target, the modules and their rows, which tool each module owns | `docs/ARCHITECTURE.md` «The target: a modular monolith» |
| the owner groups inside `Project.Logic`, the tables each writes, the journeys across them | `docs/DOMAIN-BOUNDARIES.md` |
| the projects that exist and their references | `Project.slnx`, each `backend/<Project>/<Project>.csproj` |
| **the composition — start here**: every module the host adds, in order, and the middleware order | `backend/Host/Project.Api/Program.cs` — each `AddProject…` call, followed to the method's own file (`AddProjectFiles` is in `backend/Modules/Files/Project.Files/FilesServiceCollectionExtensions.cs`; the Integration module's `AddProjectIntegrationCore` and `AddProjectIntegrations` are two calls) — and each `UseMiddleware<…>` |
| the middleware that answers before any controller (port, idempotency, queued author, errors, the call log) | `backend/Host/Project.Api/Middleware/` |
| the module's contract — its only door | `backend/<Module>.Contracts/` — `Interfaces/`, `Records/`, `Enums/` per folder |
| the tests that hold the boundaries | `tests/Project.Tests/ModuleKeysTests.cs`, `tests/Project.Tests/Architecture/DomainBoundaryTests.cs`, `tests/Project.Tests/DataAccessOwnershipTests.cs`, `tests/Project.Tests/OneTypePerFileTests.cs` |
| a module's own schema owner | `backend/Project.Data/Infrastructure/Records/OwnedSchema.cs` and its registrations |
| decisions and their dates | `CLAUDE.md` and `.factory/rules-details/` (the section by name), the register's rows |
| open questions already asked | `docs/OPEN-QUESTIONS.md` |

## Data (HLD §8, LLD «Data»)

| Fact | Where |
|---|---|
| every table and column with its Arabic description | `docs/DATA-DICTIONARY.md` (generated — never edited by hand) |
| the entities | `backend/Project.Data/Entities/<area>/` |
| the contexts and the create migrations | `backend/Project.Data/Migrations/` |
| the create scripts and their order | `deploy/oracle/` and `deploy/oracle/README.md` |
| one repository per table — every query on it | `backend/Project.Data/Repositories/` |
| the provider's error classification | `DbErrors` in `backend/Project.Data` |
| the seeded rows (lookups, settings, permissions, pages) | `backend/Project.Logic/Seeding/` (`ProjectSeeder`, `Data/` CSVs) |

## Contract and API (LLD «API contract», «Errors»)

| Fact | Where |
|---|---|
| the controllers, routes, permissions | `backend/Host/Project.Api/Controllers/` — `[RequirePermission(PermissionCodes.X)]` on each action |
| the permission catalogue | `backend/Modules/Identity/Project.Identity.Contracts/Security/PermissionCodes.cs` |
| a page's route, permission and port scope (`SEC_PAGES`) | `backend/Project.Logic/Seeding/PageCatalog.cs` — find the page whose screen calls the endpoint |
| the error catalogue (code, status, Arabic message) | `backend/BuildingBlocks/Project.Logic.Common/Errors/` (`Errors.<Area>.cs`) |
| the response envelope and its test | «API responses» in `.claude/rules/code-rules.md`; `tests/Project.Tests/ApiContractTests.cs` |
| how the API describes itself (static) | `backend/Host/Project.Api/Infrastructure/OpenApiDocumentation.cs`, the host's gate that maps it in `backend/Host/Project.Api/Program.cs` (search `MapOpenApi`), and the wire tests of the envelope and the statuses — `tests/Project.Tests/ApiContractTests.cs` and the controller's own tests (an action called directly proves the action, not the HTTP answer through the pipeline); the live description at `/openapi/v1.json` is read only from a server already running on this PC — a document never starts one, and «Workers» says who may run a live check |
| the Postman collections of the outside systems | `tools/postman/` |

## Runtime (HLD §7, §11; LLD «Concurrency», «Performance», «Async»)

| Fact | Where |
|---|---|
| settings: keys, levels, ranges, requirements | `backend/Modules/Configuration/Project.Configuration.Contracts/Settings/SettingKeys.cs` and the same folder |
| cache lifetimes | `backend/Modules/Cache/Project.Cache.Contracts/CacheLifetimes.cs`; «Caching» in `.claude/rules/code-rules.md` |
| background jobs, their schedule and contract | `backend/Modules/BackgroundJobs/Project.BackgroundJobs.Infrastructure/JobSchedule.cs` (every recurring job — a job's entry point), `backend/Modules/BackgroundJobs/Project.BackgroundJobs.Infrastructure/`, `backend/Modules/BackgroundJobs/Project.BackgroundJobs.Contracts/` |
| the workflow engine and its tables | `backend/Modules/Workflow/Project.Workflow/`, `backend/Modules/Workflow/Project.Workflow.Contracts/`; `docs/ARCHITECTURE.md` «The workflow platform» |
| concurrency and idempotency policy | `.factory/rules-details/runtime.md` |
| the numbers (targets and their status) | Project values: Performance targets; «Performance» in `.claude/rules/code-rules.md` |
| the end-to-end journeys used as tests | `docs/TestScenarios.md` |

## Outside systems (HLD §4, §9)

| Fact | Where |
|---|---|
| the ports and their records | `backend/Modules/Integrations/Project.Integrations.Contracts/` |
| the adapters | `backend/Modules/Integrations/Project.Integrations/` |
| the catalogue of systems, channels and pathways | the seeded `INTEGRATION_SYSTEMS`, `INTEGRATION_CHANNELS`, `INTEGRATION_PATHWAYS` |
| the internal mock | `tools/Project.MockServer/` |
| the old system's contracts | `docs/legacy-feed-contract.md`, `docs/sas-database-contract.md`, `docs/integrations/` |

## Deployment (HLD §10)

| Fact | Where |
|---|---|
| the environments and the build | `docs/DEPLOYMENT.md`, `deploy/publish.ps1` |
| the Kubernetes objects and the containers | `deploy/kubernetes/`, `deploy/container/` |
| what stays in a configuration file and what is a setting row | «Built once, configured per environment» in `.claude/rules/code-rules.md` (read the key names only — never print a value) |

## Client (LLD «UI design»)

| Fact | Where |
|---|---|
| every server call | `frontend/project-web/src/shared/api/endpoints.ts` |
| a resource's hooks: the query, the mutation, what each invalidates | `frontend/project-web/src/shared/api/<resource>.ts` (for example `frontend/project-web/src/shared/api/attachments.ts`) — then every screen that imports the hook |
| the query keys | `frontend/project-web/src/shared/api/queryKeys.ts` |
| the answer types | `frontend/project-web/src/shared/api/types/` |
| the labels | `frontend/project-web/src/shared/i18n/ar.ts` |
| the shared components and helpers | `frontend/project-web/src/shared/ui/`, `frontend/project-web/src/shared/utils/` |
| the screens | `frontend/project-web/src/pages/<feature>/` |
| the routes | `frontend/project-web/src/app/router.tsx` |

## Earlier documents (the shape, not the facts)

| Document | Where |
|---|---|
| the EA blueprints | `<root>/the project\Docs\Movment System\Blueprint\`, `<root>/the project\Docs\Work Quality Assurance\Blueprint\` |
| the modular-monolith target pages | `<root>/the project\Docs\Architecture\the project-Modular-Monolith-Target-V10.html` (the newest version) |
| the research behind these skills | `<root>/the project\Docs\Architecture\HLD-LLD-skills\` |
