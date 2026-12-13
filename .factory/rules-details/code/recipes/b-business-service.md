# Recipe B. A new business service

Reference: Inventory (simple) and Sales (with worker, gRPC, Integration).

1. **Decide** the bounded context: write `docs/CONTEXT-MAP.md` and `docs/UBIQUITOUS-LANGUAGE.md` for it; confirm no
   existing service owns the capability ([architecture.md «Kinds of projects»](../architecture.md#2-kinds-of-projects)).
2. **Skeleton**: create `backend/Services/<Svc>/` exactly as [backend.md «Service skeleton»](../backend.md#1-service-skeleton) (copy the
   Inventory tree and rename; keep the `.gitkeep` folders), add the projects to `Company.sln` and a `<Svc>.slnf`.
3. **Project references** per layer (Domain → `BB.Domain`; Application → Domain, Contracts, `BB.Application`;
   Infrastructure → Application, `BB.Infrastructure`, `BB.Messaging`, `BB.Caching`, `Platform.Audit.Client`,
   `Platform.Notification.Client` (and `BB.Jobs` / `Platform.Integration.Client` when used); Api →
   Application, Infrastructure, `BB.Web`, `BB.Security`, `BB.Observability`, `Platform.Authorization.Client`,
   `Platform.Notification.Client`). Package versions only in `Directory.Packages.props`.
4. **Architecture tests**: `<Svc>.ArchitectureTests/LayerDependencyTests.cs` (copy Sales', change the names). Add the
   new service's prefix to the `OtherServices` list of the other services' tests.
5. **Error codes**: a 3-letter owner code for the service in rule 5.3 and `backend/error-catalogs.json`, and
   its empty catalog in `<Svc>.Domain/Errors/` with the tool's `init` ([Recipe M](m-error-code.md), "A new
   owner").
6. **Database**: new Oracle user/schema `<SVC>`, connection string `<Svc>Db` (empty in `appsettings.json`, local value
   in `appsettings.Development.json`), `<Svc>DbContext` with the BB configurations it needs, first migration.
7. **Host**: `Program.cs` in the order of [backend.md «Api layer»](../backend.md#programcs-order); `AddPlatformObservability("<svc>")`;
   `<Svc>PermissionManifest`; `/health`, readiness, `--migrate`; `launchSettings.json` with the next free port.
8. **Kafka**: `Kafka:ClientId = <svc>-api`, `ConsumerGroupId = <svc>-service`; a `KafkaUser` named `<svc>-api` with
   topic ACLs for the manifest topics it writes (`authz.permission-manifests.v1`, `notification.realtime-topics.v1`),
   the effective permissions it reads, `audit.entries.v1` and its own topics, **and two group ACLs**: the prefix
   `<svc>-api-` and the literal `<svc>-service` (the inbox group is not covered by the prefix; copy `sales-api` in
   `kafka-users.yaml`, [messaging-integration.md «Kafka topics»](../messaging-integration.md#2-kafka-topics)). `KafkaDeployRulesTests` fails without
   them.
9. **Identity**: a machine client if it calls gRPC; `Authentication` section (audience `company-api`, `ServiceAudience`
   if it serves gRPC).
10. **Gateway**: route + cluster + openapi/swagger routes in `Web.Bff/appsettings.json`, the Swagger entry in
   `Web.Bff/Program.cs`, the destination override in `backend/BFF/deploy/helm/values.yaml`.
11. **Deploy**: `deploy/Dockerfile`, `deploy/helm/values.yaml`, CI `images` matrix, `.claude/launch.json`.
12. **Frontend**: add the service to `orval.config.ts`; `npm run generate:module -- <module>`.
13. **Docs**: root README (features, services, ports, topics, repository layout), `backend/README.md` section,
    `HOW-TO-RUN.md` settings, chart README table, [architecture.md «Services, ports and ownership»](../architecture.md#3-services-ports-and-ownership).
14. Build its first feature with Recipe A.
