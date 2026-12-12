# platform-service chart (round-2 A-09)

One chart for every backend service and the SPA. Each one's settings are in its own values file:

| Service | Values file | Schema migration |
|---|---|---|
| sales-api | `Services/Sales/deploy/helm/values.yaml` | yes |
| sales-worker | `Services/Sales/deploy/helm/values.worker.yaml` | yes (SALES EF, then HF_); install after sales-api |
| inventory-api | `Services/Inventory/deploy/helm/values.yaml` | yes |
| inventory-worker | `Services/Inventory/deploy/helm/values.worker.yaml` | yes (INVENTORY EF, then HF_); install after inventory-api |
| identity-api | `Platform/Identity/deploy/helm/values.yaml` | yes |
| authz-api | `Platform/Authorization/deploy/helm/values.yaml` | yes |
| audit-api | `Platform/Audit/deploy/helm/values.yaml` | yes |
| notification-api | `Platform/Notification/deploy/helm/values.yaml` | no |
| workflow-api | `Platform/Workflow/deploy/helm/values.yaml` | yes |
| web-bff | `BFF/deploy/helm/values.yaml` | no |
| frontend | `frontend/deploy/helm/values.yaml` | no |

Payments has no endpoints yet and no values file.

```sh
helm upgrade --install sales-api backend/deploy/helm/platform-service \
  -f backend/Services/Sales/deploy/helm/values.yaml --set image.tag=1.4.0 -n company
```

## What it creates

- **Deployment.** Runs as a non-root user (1654 for .NET, 101 for nginx) with a read-only root filesystem, no added
  capabilities and no service-account token. It rolls out with `maxUnavailable: 0`, and pods are spread over nodes.
  - Readiness is `/health/ready`: Oracle and the permission cache. A pod that fails it leaves the Service but is
    not restarted.
  - Liveness and startup are `/health`, which checks the process only.
- **Service** (ClusterIP, port 80 → 8080). Callers inside the cluster use `http://<service>/` (port 80); Web.Bff's values
  set its YARP destinations that way, while appsettings.json keeps `<service>:8080` for Compose.
- **HorizontalPodAutoscaler** with 2 to 6 replicas by CPU, and a **PodDisruptionBudget** (`maxUnavailable: 1`).
- **Ingress**, when enabled:
  - Web.Bff takes `/api`, `/bff` and `/identity`.
  - Notification takes `/hubs`, with long timeouts for WebSockets.
  - The frontend takes the rest.
  - There are no sticky sessions.
- **Migration Job** (`--migrate`), a `pre-install,pre-upgrade` hook. It runs once per release before any new pod. A
  failed migration fails the release, and the running pods keep going. Identity and Authorization seed their startup
  data (first administrator, Web.Bff's client, system roles) in the same Job (round-3 A-02); pods never seed outside
  Development.
- **Two pods at least, for every service** (round-3). Background jobs that must run once (audit retention, the AuthZ
  snapshot reconciler) take a row lock in the service's `JOB_LOCK` table, so identity, authz and audit run with
  several replicas like the rest. `DeployRulesTests` fails if a values file sets fewer than 2.

## Secrets

The chart creates no Secrets. Each service reads one Secret of settings (`envFromSecrets`), created outside the chart
(sealed secrets, external secrets operator, vault). Typical keys:

- `ConnectionStrings__<Service>Db`
- `Redis__Configuration` and `Redis__Password`
- `DataProtection__CertificatePassword`
- the observability settings

Because the Secret comes from outside, it already exists when the migration hook runs. The Kafka password comes from
the Strimzi user Secret (see `backend/deploy/kafka/README.md`).

## Sizing the Oracle pool

Each pod opens at most `Database__MaxPoolSize` connections (default 20). Oracle needs room for
`MaxPoolSize × maxReplicas` per schema user. With the defaults that is 20 × 6 = 120 for each of the six services
with a schema, so 720 sessions at full scale. Check `PROCESSES` / `SESSIONS` on the database, or lower the pool size
or `maxReplicas`.

## gRPC (internal APIs)

`grpc.enabled: true` (Sales today; Integration from phase I2) adds what BB.Grpc needs to spread calls over every pod
(docs/plans/INTEGRATION-PLAN.md §5.3):

- a second container port `grpc` (`grpc.port`, 8081, cleartext HTTP/2) and `Grpc__Port`;
- a **headless** Service `<release>-grpc` (`clusterIP: None`, `publishNotReadyAddresses: false`): its DNS name returns
  every ready pod, and callers use `dns:///<release>-grpc.<namespace>.svc.cluster.local:8081`. The normal Service is
  not used for gRPC: it balances connections, and one HTTP/2 connection would pin a caller to one pod;
- a `preStop` sleep of `grpc.drainDelaySeconds` (10 s; the grace period grows by as much), so a terminating pod
  leaves DNS before Kestrel sends GOAWAY;
- a NetworkPolicy: the gRPC port only from pods of the namespace (plus `grpc.networkPolicy.allowFromNamespaces`); the
  HTTP port stays open as before. No ingress ever routes to the gRPC port.

Rendered and linted with `helm 3.17` (`alpine/helm` image) for `sales-api` in phase I1.

## Not checked here

The templates have not been rendered on this machine (no Helm installed). Run `helm lint` and `helm template` with
each values file before the first install.
