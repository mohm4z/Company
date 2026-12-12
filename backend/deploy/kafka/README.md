# Kafka users, ACLs and topics (round-2 A-04, round-3 D-01 and B-04)

This folder is everything a Strimzi cluster named `company-kafka` needs for the services:

- `kafka-users.yaml`: one `KafkaUser` per service (SCRAM-SHA-512, `simple` authorization).
- `kafka-topics.yaml`: one `KafkaTopic` per topic the services use, and the `.dlq` twin of every topic an inbox reads.

Each user may write only the topics its service owns, read only the topics it consumes, and use only its own consumer
groups. Only `authz-api` may write `authz.effective-permissions.v1`, the topic every service trusts for permissions.

Consumer groups: every user may use any group whose name starts with `<user>-` (`patternType: prefix`). That covers
`<ClientId>-permission-cache`, `<ClientId>-realtime-topics` and any new `{ClientId}-<purpose>` group, so adding one in
code cannot break a release. A service's inbox group (`Kafka:ConsumerGroupId`, e.g. `sales-service`) is granted by name.
`Solution.ArchitectureTests/KafkaDeployRulesTests` fails the build when a group or topic in code is not covered here.

| User | Writes | Reads |
|---|---|---|
| inventory-api | inventory.warehouses.v1, audit.entries.v1, authz.permission-manifests.v1, notification.realtime.v1, notification.realtime-topics.v1 | authz.effective-permissions.v1 |
| sales-api | audit.entries.v1, authz.permission-manifests.v1, notification.realtime.v1, notification.realtime-topics.v1, inventory.warehouses.v1.dlq, integration.requests.v1, integration.results.sales.v1.dlq, integration.inbound.party-verification.v1.dlq | inventory.warehouses.v1, authz.effective-permissions.v1, integration.results.sales.v1, integration.inbound.party-verification.v1 |
| identity-api | identity.users.v1, identity.security-events.v1, audit.entries.v1, authz.permission-manifests.v1 | authz.effective-permissions.v1 |
| authz-api | authz.effective-permissions.v1, audit.entries.v1, authz.permission-manifests.v1, identity.users.v1.dlq, authz.permission-manifests.v1.dlq | identity.users.v1, authz.permission-manifests.v1, authz.effective-permissions.v1 |
| audit-api | authz.permission-manifests.v1, audit.entries.v1.dlq, identity.users.v1.dlq, identity.security-events.v1.dlq | audit.entries.v1, identity.users.v1, identity.security-events.v1, authz.effective-permissions.v1 |
| notification-api | (none) | notification.realtime.v1, notification.realtime-topics.v1, authz.effective-permissions.v1 |
| workflow-api | workflow.cases.v1, workflow.tasks.v1, workflow.jobs.v1, workflow.definitions.v1, audit.entries.v1, authz.permission-manifests.v1, notification.realtime.v1, notification.realtime-topics.v1, workflow.commands.v1.dlq | workflow.commands.v1, authz.effective-permissions.v1 |
| web-bff | (none) | authz.effective-permissions.v1 |
| integration-api | audit.entries.v1, authz.permission-manifests.v1 | authz.effective-permissions.v1 |
| integration-worker | audit.entries.v1, integration.requests.v1.dlq, integration.results.* (prefix: every caller's results topic), integration.inbound.* (prefix: every capability's inbound events) | integration.requests.v1 |
| integration-gateway | audit.entries.v1 | (none) |

The YAML file is the source of truth; the table is a summary.

No service is a client of Workflow yet. A client system is registered by giving its user Write on
`workflow.commands.v1`, Read on the Workflow topics it consumes and Write on their `.dlq` twins; the twin of a Workflow
event topic is added to `kafka-topics.yaml` and to the loop in `docker-compose.kafka.yml` with the topic's first
consumer (`docs/plans/WORKFLOW-PLAN.md` §7).

## Apply

```sh
kubectl apply -n kafka -f backend/deploy/kafka/
```

The topics use 3 replicas and `min.insync.replicas: 2` (producers send with `acks=all`), so a write survives one broker
down. A one-broker test cluster cannot host them; apply the topics there with one replica:

```sh
kubectl apply -n kafka -f backend/deploy/kafka/kafka-users.yaml
sed -e 's/replicas: 3/replicas: 1/' -e 's/min.insync.replicas: 2/min.insync.replicas: 1/' backend/deploy/kafka/kafka-topics.yaml | kubectl apply -n kafka -f -
```

## Partitions

Partitions are fixed now, before real data: the key picks the partition, so adding partitions later moves keys and
breaks per-key order for records in flight. `docker-compose.kafka.yml` uses the same numbers with one replica.

| Topic | Partitions | Key |
|---|---|---|
| identity.users.v1, identity.security-events.v1, audit.entries.v1, authz.effective-permissions.v1 | 12 | user id, or record |
| workflow.cases.v1, workflow.tasks.v1, workflow.jobs.v1, workflow.commands.v1 | 12 | root case id (commands: one key per case tree) |
| integration.requests.v1 | 12 | the caller's ordering key |
| integration.results.sales.v1 (one per calling service) | 6 | the request's ordering key |
| integration.inbound.party-verification.v1 (one per capability with inbound events) | 6 | partner id and event id |
| inventory.warehouses.v1, notification.realtime.v1 | 6 | entity id |
| authz.permission-manifests.v1, notification.realtime-topics.v1 | 3 | service name |
| workflow.definitions.v1 | 3 | definition key |
| every `.dlq` | 1 | (no order to keep) |

A topic needing more partitions later gets a new versioned topic (see `docs/reference/EVENT-COMPATIBILITY.md`), not an in-place
change.

Strimzi creates a Secret named after each user with the generated password (key `password`). Copy it into the
service's namespace, or use a replicator (for example reflector or external secrets). The Helm chart reads it as
`Kafka__SaslPassword` (`backend/deploy/helm/platform-service`).

## What the services need

| Setting | Value in Kubernetes |
|---|---|
| `Kafka__BootstrapServers` | the TLS listener, e.g. `company-kafka-kafka-bootstrap.kafka.svc:9093` |
| `Kafka__SecurityProtocol` | `SaslSsl` |
| `Kafka__SaslMechanism` | `ScramSha512` |
| `Kafka__SaslUsername` / `Kafka__SaslPassword` | the KafkaUser and its Secret |
| `Kafka__SslCaLocation` | Strimzi's cluster CA (`<cluster>-cluster-ca-cert`, key `ca.crt`) |

Outside `Development`, a service refuses to start with `Plaintext` or `SaslPlaintext` unless `Kafka__AllowPlaintext`
is `true`. Only the local many-pod compose stack (`docker-compose.multipod.yml`) sets that. Mutual TLS also works:
`SecurityProtocol: Ssl` with `SslCertificateLocation` and `SslKeyLocation`.

## Dead-letter topics (round-2 A-03)

Every consumed topic has a `<topic>.dlq` twin (1 partition, 14 days). A message that still fails after
`Kafka__ConsumerMaxAttempts` tries (default 10) goes there, with its headers plus `dlq-*` headers (consumer group,
error, attempts, source position, time). It is not dead-lettered while the service's database is down, so an outage
does not empty a topic into the DLQ. The `.dlq` topics are in `kafka-topics.yaml` (and `docker-compose.kafka.yml`
locally). Replay is manual for now.
