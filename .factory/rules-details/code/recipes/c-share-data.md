# Recipe C. Sharing data between two services

1. Prefer an event from the owner and a copy in the reader ([messaging-integration.md «Choosing the transport»](../messaging-integration.md#1-choosing-the-transport)).
2. Owner: event records + topic + samples, `outbox.Enqueue` in every command that changes the data, a `republish`
   operator endpoint.
3. Reader: a local aggregate for the copy (`FromInventory(...)`, `ApplyChange(...)`, `MarkRemoved(...)`, ignores older
   events), its table and migration, consumer + Application handler, cache invalidation after save, realtime change.
4. Topics, `.dlq`, ACLs as code; contract samples; tests.
5. Only if the reader truly must wait for a fresh answer: gRPC (Recipe D).
