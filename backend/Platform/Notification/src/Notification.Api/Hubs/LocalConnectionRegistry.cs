using System.Collections.Concurrent;

namespace Notification.Api.Hubs;

/// <summary>
/// The hub connections of <b>this</b> pod (docs/plans/CACHING-REALTIME-PLAN.md §6 "SignalR backplane"), kept by
/// <see cref="NotificationHub"/> on connect and disconnect. <c>resync</c> after a backplane outage goes to these only,
/// never to <c>Clients.All</c> (that would make every client on every pod refetch at once).
/// </summary>
public sealed class LocalConnectionRegistry
{
    private readonly ConcurrentDictionary<string, byte> _connections = new(StringComparer.Ordinal);

    public int Count => _connections.Count;

    public void Add(string connectionId) => _connections.TryAdd(connectionId, 0);

    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    public IReadOnlyList<string> Snapshot() => [.. _connections.Keys];
}
