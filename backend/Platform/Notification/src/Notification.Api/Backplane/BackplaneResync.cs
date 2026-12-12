using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Notification.Api.Hubs;
using Notification.Contracts.Hub;
using StackExchange.Redis;

namespace Notification.Api.Backplane;

/// <summary>
/// Sends <c>resync</c> to <b>this pod's</b> connections when its backplane connection comes back after a failure
/// (docs/plans/CACHING-REALTIME-PLAN.md §6 "SignalR backplane"): while the pod was cut off from Redis it missed every message,
/// so its clients refetch what they show. Other pods are not touched; they lost nothing.
/// </summary>
/// <remarks>
/// It follows the backplane's own multiplexer (the subscription connection carries the backplane) and resolves the hub
/// context only when it sends: the hub lifetime manager creates the multiplexer, so it cannot be a constructor dependency.
/// Messages go to each local connection directly (<c>Clients.Client</c>, which writes to a local connection without
/// Redis), not as one multi-connection send, which the Redis lifetime manager would publish through Redis.
/// </remarks>
public sealed partial class BackplaneResync(
    LocalConnectionRegistry connections,
    IServiceProvider services,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider,
    ILogger<BackplaneResync> logger)
{
    private int _down;

    /// <summary>Follows <paramref name="multiplexer"/>'s subscription connection.</summary>
    public void Attach(IConnectionMultiplexer multiplexer)
    {
        multiplexer.ConnectionFailed += (_, e) =>
        {
            if (e.ConnectionType == ConnectionType.Subscription)
            {
                Interlocked.Exchange(ref _down, 1);
            }
        };
        multiplexer.ConnectionRestored += (_, e) =>
        {
            if (e.ConnectionType == ConnectionType.Subscription && Interlocked.Exchange(ref _down, 0) == 1)
            {
                _ = ResyncAfterDelayAsync();
            }
        };
        if (!multiplexer.IsConnected)
        {
            // Not reachable at startup: the first successful connection is a restore too (connections made meanwhile
            // missed everything).
            Interlocked.Exchange(ref _down, 1);
        }
    }

    /// <summary>Sends <c>resync</c> to every connection of this pod. Returns how many were sent.</summary>
    internal async Task<int> ResyncLocalConnectionsAsync()
    {
        var ids = connections.Snapshot();
        if (ids.Count == 0)
        {
            Log.Resynced(logger, 0);
            return 0;
        }

        var hub = services.GetRequiredService<IHubContext<NotificationHub>>();
        var sent = 0;
        foreach (var id in ids)
        {
            try
            {
                await hub.Clients.Client(id).SendAsync(NotificationHubContract.Resync);
                sent++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The connection went away meanwhile; it reconnects and refetches on its own.
                Log.ResyncFailed(logger, exception, id);
            }
        }

        Log.Resynced(logger, sent);
        return sent;
    }

    private async Task ResyncAfterDelayAsync()
    {
        try
        {
            await Task.Delay(options.Value.ResyncDelay, timeProvider);
            await ResyncLocalConnectionsAsync();
        }
        catch (Exception exception)
        {
            Log.ResyncFailed(logger, exception, "(all)");
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "SignalR backplane connection restored: sent resync to {ConnectionCount} local connections")]
        public static partial void Resynced(ILogger logger, int connectionCount);

        [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Could not send resync to connection {ConnectionId}")]
        public static partial void ResyncFailed(ILogger logger, Exception exception, string connectionId);
    }
}
