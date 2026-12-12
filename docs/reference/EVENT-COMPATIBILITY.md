# Event compatibility

Round 3, item 9 (B-05). This page covers the rules for changing an event that goes through Kafka, so that a producer
and its consumers can be deployed separately.

## Why

A consumer compiles against its producer's contracts project:

- Sales reads `Inventory.Contracts`;
- Audit and Authorization read `Identity.Contracts`;
- every service's `Platform.Authorization.Client` reads `AuthZ.Contracts`.

The compiler does not protect the running system:

- Services are deployed one at a time. For a while a new producer writes for old consumers, and an old producer writes
  for new consumers.
- A topic still holds messages written by older versions (up to its retention), and a compacted topic holds them for
  good. A consumer that starts from the beginning reads them all.
- Messages in a dead-letter topic are replayed later, possibly by a newer consumer. A `.dlq` copy keeps the message's
  headers and adds the `dlq-*` headers and `error.code`, `error.id`, `error.kind` (`transient` / `permanent`;
  05 §5, docs/plans/ERROR-HANDLING-PLAN.md §7). Consumers ignore headers they do not read, so a replayed copy is handled
  like the original (a dead-lettered message wrote no inbox row).

## The rules

1. **A topic name ends in its version**: `<service>.<things>.v<n>`, e.g. `inventory.warehouses.v1`.
2. **Within a version, only additive changes are allowed:**
   - Allowed:
     - a **new field**, which must be optional: nullable, or a constructor parameter with a default. Messages written
       before the change do not have it.
     - a **new event type** on the topic. Consumers log and skip an `event-type` they do not know
       (`KafkaInboxConsumer`).
     - a **new allowed value** of a string field, if the consumers already handle unknown values. Check each consumer
       first.
   - Not allowed:
     - removing or renaming a field;
     - renaming the event type: the `event-type` header is the record's class name;
     - changing a field's JSON type or meaning (a string becoming a number, local time becoming UTC);
     - making an optional field required, or sending null in a field that was never null;
     - changing the message key, because the key decides the partition and so the order per entity.
3. **Consumers ignore fields they do not know.** Event payloads use `MessageHeaders.JsonOptions`, which skips unmapped
   members. Never set `UnmappedMemberHandling.Disallow` or `[JsonRequired]` on an event contract.
4. **A breaking change gets a new topic `.v<n+1>`.** The same applies when a topic needs more partitions. The steps:
   1. The producer writes to both topics, with the new contract in a new record type or namespace on `.v<n+1>`.
   2. Each consumer moves to `.v<n+1>` with a **new consumer group**, which starts at the earliest offset. The outbox
      gives each copy its own message id, so the inbox does not see the two copies as one. The consumer may handle an
      event a second time from the new topic. That is harmless when the handler applies full state or keeps the higher
      version, as the warehouse, user and permission handlers do. Check this for the consumer you move.
   3. When no consumer reads `.v<n>` (their consumer lag is gone from the dashboard, docs/reference/METRICS.md), the producer
      stops writing to it. Delete the topic after its retention, along with its ACLs in `deploy/kafka/kafka-users.yaml`.
5. **Every event has a baseline sample.** It lives in its producer's contracts project at
   `Samples/<topic>/<EventType>.json`: the oldest shape that can still be on that topic.
   - Write it once, when the event is created.
   - When a field is added, do **not** add the field to the existing sample. The sample stands for the messages that
     do not have it.
   - A `.v<n+1>` topic gets its own samples folder.

## The contract tests

`Solution.ArchitectureTests/EventContractTests.cs` runs with `dotnet test Company.sln`, locally and in CI
(`.github/workflows/ci.yml`). For every sample it checks that the current contract:

- **reads** it: every field of the sample is still a property (nothing removed or renamed), every property the sample
  lacks is optional, no required value is null, and the payload deserializes with the consumers' options. This covers
  old messages read by a new consumer.
- **writes every field of it back**, with the same values. A property that is ignored, renamed with an attribute, or
  given a different format fails. This covers a new producer and an old consumer.
- **reads it with unknown fields added** at every level, and gets the same result. This covers a newer producer and
  this consumer.

The tests also check that:

- every event a consumer reads (`case nameof(...)`, `Read<...>`, `Deserialize<...>` in a `*Consumer.cs`) has a sample;
- every sample folder names a topic of its producer;
- every topic name ends in `.v<n>`.

Removing, renaming or retyping a field usually fails to compile first, because the consumers reference the type. The
tests are what catch the changes the compiler allows: a new required field, a `[JsonPropertyName]` or `[JsonIgnore]`,
a nullable value that is now sent as null, and a sample that went missing.

## Checklist for an event change

- [ ] The change is in the "allowed" list above, or it goes to a new `.v<n+1>` topic.
- [ ] A new field is nullable or has a default, and the existing sample is unchanged.
- [ ] A new event type has a sample, and its consumers have been told what to do with it.
- [ ] `dotnet test` is green.
