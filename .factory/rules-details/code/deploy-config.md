# Deployment, configuration and CI

How a deployable is built, configured, migrated and released. Binding rules: Article 10 below.
Operating guide for each environment: [HOW-TO-RUN.md](../../../HOW-TO-RUN.md). Chart guide:
[`backend/deploy/helm/platform-service/README.md`](../../../backend/deploy/helm/platform-service/README.md).

---

## Article 10. Everything ships through the same pipeline

10.1 Every deployable has a Dockerfile under its service's `deploy/` (non-root, read-only file system) and is
deployed with the one shared Helm chart `backend/deploy/helm/platform-service`, with at least two pods and a
PodDisruptionBudget. *Enforced by:* `DeployRulesTests`, `BffDeployRulesTests`.

10.2 Infrastructure is code: Kafka topics and users in `backend/deploy/kafka` **and** `backend/docker-compose.kafka.yml`,
each topic with its `.dlq` twin; alerts and dashboards in `backend/deploy/observability`. Nothing is created by hand in a
real environment. *Enforced by:* `KafkaDeployRulesTests`.

10.3 Every service is safe with many pods: no in-memory state that must be shared, no "only one pod does X" without
`IJobLock` / the outbox lock, caches invalidated through the backplane.

---
## 1. Images

Every deployable has a Dockerfile in its service's `deploy/` folder, built with the **solution root `backend/` as the
context** (the frontend: `frontend/`).

```dockerfile
# Build context: the solution root.
#   docker build -f Services/Sales/deploy/Dockerfile -t sales-api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish "Services/Sales/src/Sales.Api/Sales.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
# Run as the image's unprivileged "app" user (UID $APP_UID = 1654), never root. Nothing is written under /app.
USER $APP_UID
# 8080: HTTP/1.1 (REST, health, metrics). A service that serves gRPC declares both ports: EXPOSE 8080 8081
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Sales.Api.dll"]
```

A Dockerfile comment is a line that **starts** with `#`. Text after an instruction on the same line is part of its
arguments (`EXPOSE 8080 # http` tries to expose ports named `#` and `http` and fails the build), so explanations always
go on their own line above the instruction. `EXPOSE` only documents the ports; the chart's `grpc.enabled` opens 8081
(see `backend/Platform/Integration/deploy/Dockerfile`: `EXPOSE 8080 8081`).

| Deployable kind | File | Image name |
|---|---|---|
| API | `deploy/Dockerfile` | `<svc>-api` |
| Worker | `deploy/Dockerfile.worker` | `<svc>-worker` |
| Partner gateway (Integration) | `deploy/Dockerfile.gateway` | `integration-gateway` |
| Frontend | `frontend/deploy/Dockerfile` (node build → `nginx-unprivileged`, port 8080, `/healthz`) | `frontend` |

Rules: multi-stage, official Microsoft / nginx-unprivileged bases, non-root user, no secrets, no development settings,
no `appsettings.Development.json` effects (the chart sets `environment: Production`). A new image is added to the CI
`images` matrix, which asserts the image user is not root.

## 2. Ports

- Container: **8080** HTTP/1.1 (REST, health, metrics), **8081** HTTP/2 h2c (gRPC, only when `grpc.enabled`).
- Kubernetes `Service` port 80 → 8080; Web.Bff destinations use `http://<release>/`. Compose uses
  `http://<svc>:8080/`. gRPC addresses use the headless `dns:///<release>-grpc...:8081`.
- Development ports come from `launchSettings.json` (table in [architecture.md «Services, ports and ownership»](architecture.md#3-services-ports-and-ownership)).

## 3. Helm: one chart for everything

`backend/deploy/helm/platform-service` deploys every backend deployable and the SPA. **Never create a per-service
chart.** A service only adds values files:

```yaml
# backend/Services/Sales/deploy/helm/values.yaml
service: sales-api                           # release name = Kafka user = Kafka:ClientId
image:
  repository: registry.example.com/company/sales-api
kafka:
  user: sales-api
migrations:
  enabled: true                              # runs `--migrate` as a pre-install/pre-upgrade Job
grpc:
  enabled: true                              # only if it serves gRPC
envFromSecrets: [sales-api-settings]         # created outside the chart
env:
  Database__MaxPoolSize: "20"
  ServiceClient__ClientId: sales-api
  Grpc__Clients__integration__Address: dns:///integration-api-grpc:8081
```

What the chart guarantees (do not override downwards):

- ≥ 2 pods (`replicas: 2`, HPA min 2 / max 6 on CPU), PodDisruptionBudget `maxUnavailable: 1`, rolling update
  `maxSurge: 1, maxUnavailable: 0`, topology spread by host. *Enforced by:* `DeployRulesTests`.
- Pod security: `runAsNonRoot`, `readOnlyRootFilesystem`, all capabilities dropped, `seccompProfile: RuntimeDefault`,
  no service-account token, a `/tmp` emptyDir.
- Probes: readiness `/health/ready`, liveness and startup `/health`.
- Kafka over SASL_SSL with the Strimzi user's password and the cluster CA.
- `ServiceMonitor` for `/metrics`; a headless gRPC Service, NetworkPolicy and preStop drain when gRPC is on.
- Migrations as a hook Job running `--migrate`, before any new pod starts.
- **No Secrets and no ConfigMaps**: secrets come from `envFromSecrets` created by the secrets store.

Release order: Identity and Authorization before the services that need them; a service's API release before its
worker, never both at once. Run `helm lint` and `helm template` with each values file before the first install.

## 4. Configuration

| Where | What |
|---|---|
| `appsettings.json` | Structure and **non-secret** defaults; secrets present as empty strings (`"SalesDb": ""`, `"ClientSecret": ""`) |
| `appsettings.Development.json` | Local values, including throwaway development passwords |
| Helm `env` | Non-secret per-environment values as `Section__Key` |
| Kubernetes Secret (via `envFromSecrets`) | Connection strings, Redis connection strings, client secrets, keys |

Rules:

1. Settings are read through options classes bound to a section (`Kafka`, `Redis`, `Database`, `Authentication`,
   `ServiceClient`, `Grpc`, `Observability`, `Caching`, `Jobs`, feature sections like `Sales:Customers`). Each options
   class has `const string SectionName`.
2. Required settings are validated at start: a service **refuses to start** with a missing connection string, a
   plaintext Kafka outside Development, a Redis without a password, a non-DNS gRPC address, an unknown encryption key.
   Add the same kind of check for every new required setting.
3. Names: connection strings `<Svc>Db`; `Kafka:ClientId` = deployable name; `Kafka:ConsumerGroupId` = `<svc>-service`;
   `ServiceClient:ClientId` = deployable name; `Redis:Environment` = `dev` / `stg` / `prod` (key prefix).
4. Feature switches are options (`Sales:Customers:TaxNumberVerification = Required | Off`), not compile-time flags.
5. Never commit a real secret. `.gitignore` excludes `appsettings.*.local.json`, `*.pfx`, `*.key`, `.env.local`.
6. A new setting is documented in the same change: in the service's appsettings (empty or default), in its Helm values
   or the list of its Secret keys, and in HOW-TO-RUN section 3.5 when an environment must provide it.

## 5. Infrastructure as code

| Piece | Files | Test |
|---|---|---|
| Kafka topics | `backend/deploy/kafka/kafka-topics.yaml` + `backend/docker-compose.kafka.yml` | `KafkaDeployRulesTests` |
| Kafka users and ACLs | `backend/deploy/kafka/kafka-users.yaml` | `KafkaDeployRulesTests` |
| Gateway routes | `backend/BFF/Web.Bff/appsettings.json` + `backend/BFF/deploy/helm/values.yaml` (one destination override per cluster) | `BffDeployRulesTests`, `GrpcRulesTests` |
| Alerts | `backend/observability/metrics/alerts.yaml` + `backend/deploy/observability/prometheus-rule.yaml` | `MetricsDeployRulesTests`, promtool |
| Dashboard | `backend/deploy/observability/dashboards/make_dashboard.py` → `company-services.json` | `MetricsDeployRulesTests` |
| Logs | `backend/observability/elasticsearch`, `kibana/saved-objects.ndjson`, `filebeat/filebeat.yml` | |
| Ingress | per-release `ingress` values: `/api`, `/bff`, `/identity` → Web.Bff; `/hubs` → Notification; `/` → frontend | |

Nothing is created by hand in a real environment. If a cluster needs it, it is in these files.

## 6. Local development

| Need | Command (from `backend/`) |
|---|---|
| Oracle | `docker run ... gvenzl/oracle-free:23-slim-faststart` + `createAppUser <SCHEMA>` (root README) |
| Kafka + Kafka UI | `docker compose -f docker-compose.kafka.yml up -d` |
| Redis + RedisInsight | `docker compose -f docker-compose.redis.yml up -d` |
| Elasticsearch + Kibana | `docker compose -f docker-compose.observability.yml up -d` |
| Prometheus + Grafana | `docker compose -f docker-compose.metrics.yml up -d` |
| Several pods of each service (Production mode, nginx) | `docker-compose.multipod.yml` |
| A service | `dotnet run --project <path> --launch-profile http` (migrates in Development) |
| The SPA | `cd frontend && npm run dev` |

`.claude/launch.json` lists every service for the preview tools. A new deployable gets an entry there.

## 7. CI (`.github/workflows/ci.yml`)

The checks of a change, as jobs. `.github/workflows/ci.yml` runs them on GitHub on every push to `main` and every pull
request. CHECK (Project values: Check commands) is what a developer runs before the pull request; it does not cover
the jobs `backend-oracle`, `workflow-oracle-upgrade`, `protos`, `alert-rules` and `images`, which only CI runs:

| Job | What |
|---|---|
| `backend` | restore, `dotnet build -c Release` (warnings are errors), `dotnet test` (unit, architecture, deploy-rule, contract tests), timing tests alone |
| `backend-oracle` | Oracle in a container, `--migrate`, the Oracle-backed tests (fails if a project ran no test) |
| `workflow-oracle-upgrade` | Workflow online-migration check |
| `protos` | `buf lint`; on PRs `buf breaking` against `main` |
| `alert-rules` | promtool `check rules` and `test rules` |
| `frontend` | `npm ci`, lint, typecheck, test, build |
| `images` | builds every image (not pushed yet) and asserts a non-root user |

A pull request merges as `CLAUDE.md` «Delivery» says. A new deployable is added to the `images` matrix; a new Oracle test
project to `backend-oracle`; a new proto module to `buf.yaml`.

## 8. Checklist: a new deployable

1. Dockerfile in `deploy/` (context `backend/`, non-root, `EXPOSE` matching its ports).
2. `deploy/helm/values*.yaml` with `service`, `image.repository`, `kafka.user`, `migrations.enabled`, `envFromSecrets`.
3. `KafkaUser` + topics/ACLs; gateway route + Web.Bff Helm destination; ingress if public.
4. CI `images` matrix; `.claude/launch.json`; dev port in `launchSettings.json`.
5. Rows in the chart README, HOW-TO-RUN (settings it refuses to start without), root README (services and ports).
6. `dotnet test Company.sln` passes (deploy-rule tests).
