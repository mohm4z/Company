namespace Notification.Contracts.Events;

/// <summary>
/// "Something changed, refetch it" (docs/plans/CACHING-REALTIME-PLAN.md §6 "Message"), on <see cref="RealtimeTopics.Changes"/>.
/// No business fields: clients refetch through the permission-checked APIs. Trace context travels in the Kafka headers.
/// </summary>
/// <param name="Topic">The realtime topic, <c>{service}.{entities}</c>, e.g. <c>inventory.warehouses</c>.</param>
/// <param name="EntityType">E.g. <c>Warehouse</c>.</param>
/// <param name="EntityId">The changed entity; null when the whole topic changed (e.g. a republish).</param>
/// <param name="Kind"><c>Created</c>, <c>Updated</c>, <c>Deleted</c> or <c>Changed</c>.</param>
/// <param name="UserId">Set: only this user's connections get it. Null: the connections subscribed to <paramref name="Topic"/>.</param>
/// <param name="OccurredAt">When the change was made; Notification skips messages that are too old to matter.</param>
public sealed record RealtimeChange(
    string Topic,
    string EntityType,
    string? EntityId,
    string Kind,
    Guid? UserId,
    DateTimeOffset OccurredAt)
{
    /// <summary><c>{topic}/{entityId}</c>, or the topic alone when no entity is named.</summary>
    public static string MessageKey(string topic, string? entityId) =>
        string.IsNullOrEmpty(entityId) ? topic : $"{topic}/{entityId}";
}
