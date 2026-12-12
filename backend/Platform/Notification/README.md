# Notification

Realtime change notifications over SignalR (docs/plans/CACHING-REALTIME-PLAN.md §6, phase C3).

- `src/Notification.Api`: the hub `/hubs/notification` (port 5065), the Kafka consumers of `notification.realtime.v1`
  (changes) and `notification.realtime-topics.v1` (each service's topics and permissions), the Redis backplane.
- `src/Notification.Contracts`: topic names, `RealtimeChange`, `RealtimeTopicManifest`, hub method and event names.
- `src/Platform.Notification.Client`: what a service references. `AddPlatformRealtime(configuration, "<service>",
  topics => ...)` registers `IRealtimeNotifier` (writes a `RealtimeChange` to the service's outbox, same transaction)
  and publishes the topic manifest.

How to run it and the production ingress note: `backend/README.md`, section "Realtime: Notification service".
