using System.Net;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BB.Redis;

/// <summary>
/// Logs the connection state of one role <b>once per transition</b>, never per command or per reconnect attempt
/// (docs/plans/CACHING-REALTIME-PLAN.md §4): connected or not reachable at startup, then failed → restored → failed …
/// StackExchange.Redis raises one event per physical connection (interactive and subscription) and one per failed
/// retry; they collapse into one line here. A switch of primary (Sentinel failover) is logged when it is broadcast, and
/// a reconfiguration that finds the role connected again counts as restored.
/// </summary>
internal sealed class RedisConnectionMonitor(RedisRole role, ILogger logger)
{
    private readonly Lock _gate = new();
    private bool _down;

    public RedisRole Role => role;

    /// <summary>Logs the outcome of the first connect, then follows the multiplexer's events.</summary>
    public void Attach(IConnectionMultiplexer multiplexer)
    {
        multiplexer.ConnectionFailed += (_, e) => OnFailed(e.EndPoint, e.FailureType, e.Exception);
        multiplexer.ConnectionRestored += (_, e) => OnRestored(e.EndPoint);
        multiplexer.ConfigurationChanged += (_, e) => OnReconfigured(e.EndPoint, multiplexer.IsConnected);
        multiplexer.ConfigurationChangedBroadcast += (_, e) => RedisLog.TopologyChanged(logger, role, Describe(e.EndPoint));

        OnStarted(multiplexer.GetEndPoints(), multiplexer.IsConnected);
    }

    internal void OnStarted(IReadOnlyCollection<EndPoint> endPoints, bool isConnected)
    {
        var described = string.Join(", ", endPoints.Select(Describe));
        lock (_gate)
        {
            if (isConnected)
            {
                _down = false;
                RedisLog.Connected(logger, role, described);
            }
            else if (!_down)
            {
                _down = true;
                RedisLog.NotReachableAtStartup(logger, role, described);
            }
        }
    }

    internal void OnFailed(EndPoint? endPoint, ConnectionFailureType failureType, Exception? exception)
    {
        lock (_gate)
        {
            if (_down)
            {
                return;
            }

            _down = true;
        }

        RedisLog.ConnectionFailed(logger, exception, role, Describe(endPoint), failureType);
    }

    internal void OnRestored(EndPoint? endPoint)
    {
        lock (_gate)
        {
            if (!_down)
            {
                return;
            }

            _down = false;
        }

        RedisLog.ConnectionRestored(logger, role, Describe(endPoint));
    }

    internal void OnReconfigured(EndPoint? endPoint, bool isConnected)
    {
        if (isConnected)
        {
            OnRestored(endPoint);
        }
    }

    /// <summary>Host and port only: a connection string (with its password) is never logged.</summary>
    internal static string Describe(EndPoint? endPoint) => endPoint switch
    {
        null => "(unknown)",
        DnsEndPoint dns => $"{dns.Host}:{dns.Port}",
        _ => endPoint.ToString() ?? "(unknown)",
    };
}

internal static partial class RedisLog
{
    public const string Category = "BB.Redis";

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Redis {RedisRole} connected to {RedisEndpoint}")]
    public static partial void Connected(ILogger logger, RedisRole redisRole, string redisEndpoint);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Redis {RedisRole} not reachable at {RedisEndpoint} on startup; retrying in the background")]
    public static partial void NotReachableAtStartup(ILogger logger, RedisRole redisRole, string redisEndpoint);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Redis {RedisRole} connection to {RedisEndpoint} failed ({RedisFailureType}); retrying in the background")]
    public static partial void ConnectionFailed(ILogger logger, Exception? exception, RedisRole redisRole, string redisEndpoint, ConnectionFailureType redisFailureType);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Redis {RedisRole} connection to {RedisEndpoint} restored")]
    public static partial void ConnectionRestored(ILogger logger, RedisRole redisRole, string redisEndpoint);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Redis {RedisRole} topology change broadcast by {RedisEndpoint} (primary or replica switch)")]
    public static partial void TopologyChanged(ILogger logger, RedisRole redisRole, string redisEndpoint);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "Redis {RedisRole} connection could not be created")]
    public static partial void ConnectFailedUnexpectedly(ILogger logger, Exception exception, RedisRole redisRole);
}
