using System.Net;
using BB.Redis.Tests.Support;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BB.Redis.Tests;

/// <summary>One log line per transition, never per event or retry (docs/plans/CACHING-REALTIME-PLAN.md §4).</summary>
public class ConnectionMonitorTests
{
    private static readonly EndPoint Server = new DnsEndPoint("redis-0", 6379);

    private readonly CapturingLoggerProvider _logs = new();

    [Fact]
    public void Connected_at_startup_is_logged_once()
    {
        var monitor = Monitor(RedisRole.Cache);

        monitor.OnStarted([Server], isConnected: true);

        var line = Assert.Single(_logs.Lines);
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Equal("Redis Cache connected to redis-0:6379", line.Message);
    }

    [Fact]
    public void An_outage_logs_one_failure_and_one_restore()
    {
        var monitor = Monitor(RedisRole.Coordination);
        monitor.OnStarted([Server], isConnected: true);

        // Interactive and subscription connections fail, then every retry fails again.
        monitor.OnFailed(Server, ConnectionFailureType.SocketFailure, new InvalidOperationException("socket closed"));
        monitor.OnFailed(Server, ConnectionFailureType.SocketFailure, null);
        monitor.OnFailed(Server, ConnectionFailureType.UnableToConnect, null);
        monitor.OnFailed(Server, ConnectionFailureType.UnableToConnect, null);
        // Both connections come back.
        monitor.OnRestored(Server);
        monitor.OnRestored(Server);

        Assert.Collection(
            _logs.Lines,
            started => Assert.Equal(1, started.EventId),
            failed =>
            {
                Assert.Equal(LogLevel.Warning, failed.Level);
                Assert.Equal("Redis Coordination connection to redis-0:6379 failed (SocketFailure); retrying in the background", failed.Message);
                Assert.IsType<InvalidOperationException>(failed.Exception);
            },
            restored =>
            {
                Assert.Equal(LogLevel.Information, restored.Level);
                Assert.Equal("Redis Coordination connection to redis-0:6379 restored", restored.Message);
            });
    }

    [Fact]
    public void Every_new_outage_is_logged_again()
    {
        var monitor = Monitor(RedisRole.Cache);
        monitor.OnStarted([Server], isConnected: true);

        monitor.OnFailed(Server, ConnectionFailureType.SocketFailure, null);
        monitor.OnRestored(Server);
        monitor.OnFailed(Server, ConnectionFailureType.SocketFailure, null);
        monitor.OnRestored(Server);

        Assert.Equal([1, 3, 4, 3, 4], _logs.Lines.Select(line => line.EventId));
    }

    [Fact]
    public void Not_reachable_at_startup_counts_as_the_failure()
    {
        var monitor = Monitor(RedisRole.Cache);

        monitor.OnStarted([Server, new DnsEndPoint("redis-1", 6379)], isConnected: false);
        monitor.OnFailed(Server, ConnectionFailureType.UnableToConnect, null);
        monitor.OnFailed(Server, ConnectionFailureType.UnableToConnect, null);
        monitor.OnRestored(Server);

        Assert.Collection(
            _logs.Lines,
            notReachable =>
            {
                Assert.Equal(LogLevel.Warning, notReachable.Level);
                Assert.Equal("Redis Cache not reachable at redis-0:6379, redis-1:6379 on startup; retrying in the background", notReachable.Message);
            },
            restored => Assert.Equal(4, restored.EventId));
    }

    [Fact]
    public void A_reconfiguration_that_finds_the_role_connected_again_counts_as_restored()
    {
        // Sentinel failover: the old primary never comes back, the multiplexer moves to the new one.
        var monitor = Monitor(RedisRole.Coordination);
        monitor.OnStarted([Server], isConnected: true);
        monitor.OnFailed(Server, ConnectionFailureType.SocketFailure, null);

        monitor.OnReconfigured(new DnsEndPoint("redis-1", 6379), isConnected: false);
        monitor.OnReconfigured(new DnsEndPoint("redis-1", 6379), isConnected: true);
        monitor.OnReconfigured(new DnsEndPoint("redis-1", 6379), isConnected: true);

        Assert.Equal([1, 3, 4], _logs.Lines.Select(line => line.EventId));
        Assert.Equal("Redis Coordination connection to redis-1:6379 restored", _logs.Lines[^1].Message);
    }

    [Fact]
    public void Restored_without_a_failure_logs_nothing()
    {
        var monitor = Monitor(RedisRole.Cache);
        monitor.OnStarted([Server], isConnected: true);

        monitor.OnRestored(Server);
        monitor.OnReconfigured(Server, isConnected: true);

        Assert.Single(_logs.Lines);
    }

    [Fact]
    public void Endpoints_are_logged_as_host_and_port_only()
    {
        Assert.Equal("redis-0:6379", RedisConnectionMonitor.Describe(Server));
        Assert.Equal("127.0.0.1:6379", RedisConnectionMonitor.Describe(new IPEndPoint(IPAddress.Loopback, 6379)));
        Assert.Equal("(unknown)", RedisConnectionMonitor.Describe(null));
    }

    private RedisConnectionMonitor Monitor(RedisRole role) =>
        new(role, _logs.CreateLogger(RedisLog.Category));
}
