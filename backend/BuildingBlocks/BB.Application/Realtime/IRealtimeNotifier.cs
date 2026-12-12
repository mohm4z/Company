namespace BB.Application.Realtime;

/// <summary>
/// Tells connected clients that something changed, so they refetch it through the API (docs/plans/CACHING-REALTIME-PLAN.md
/// §6, decisions D5 and D6). The message is thin: a topic, the entity and the kind of change, never business fields.
/// <para>
/// Call it in a command handler (or a projection handler) <b>before</b> the unit of work saves: the message is written to
/// the service's own outbox and commits or rolls back with the change. The Notification service then forwards it to the
/// clients subscribed to the topic. Implemented by <c>Platform.Notification.Client</c>
/// (<c>AddPlatformRealtime</c>), which also declares the service's topics and the permissions they need.
/// </para>
/// </summary>
public interface IRealtimeNotifier
{
    /// <summary>Queues a change message for <paramref name="topic"/> in the outbox of the current unit of work.</summary>
    /// <param name="topic">A topic the service declared, <c>{service}.{entities}</c>, e.g. <c>inventory.warehouses</c>.</param>
    /// <param name="entityType">The changed entity's type, e.g. <c>Warehouse</c>.</param>
    /// <param name="entityId">Its id; null when the whole topic changed (e.g. a republish).</param>
    /// <param name="kind">One of <see cref="RealtimeKind"/>.</param>
    /// <param name="userId">Set: only this user's connections get it. Null: every connection subscribed to the topic.</param>
    void Changed(string topic, string entityType, string? entityId, string kind, Guid? userId = null);
}
