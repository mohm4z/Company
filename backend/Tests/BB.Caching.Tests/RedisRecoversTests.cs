using System.Net;
using System.Net.Sockets;
using BB.Caching.Tests.Support;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace BB.Caching.Tests;

/// <summary>
/// Redis stops, a pod writes and invalidates while it is down, Redis comes back (docs/plans/CACHING-REALTIME-PLAN.md §9):
/// once the memory copies expire, no pod may serve the value from before the write. Needs Docker (Testcontainers).
/// </summary>
public sealed class RedisRecoversTests : IAsyncLifetime
{
    private const string Tag = "inventory:warehouses";
    private const string Key = "warehouses:v1:all";

    // A fixed host port: a stopped and restarted container keeps it, so the pods reconnect to the same address.
    private readonly RedisContainer _container = new RedisBuilder(RedisContainerFixture.Image).WithPortBinding(FreePort(), 6379).WithCommand("--appendonly", "yes").Build();
    private readonly FakeSource _oracle = new();
    private readonly Dictionary<string, string?> _settings = new()
    {
        ["Caching:MemoryDuration"] = "00:00:01",
        ["Caching:JitterMaxDuration"] = "00:00:00",
        ["Caching:CircuitBreakerDuration"] = "00:00:01",
    };

    private CacheHost _a = null!;
    private CacheHost _b = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _a = await CacheHost.StartAsync(_container.GetConnectionString(), settings: _settings);
        _b = await CacheHost.StartAsync(_container.GetConnectionString(), settings: _settings);
        // Both pods connected and subscribed first: a pod still connecting reads the source, not B's copy in Redis.
        await using var admin = await ConnectionMultiplexer.ConnectAsync(_container.GetConnectionString() + ",allowAdmin=true,abortConnect=false,connectTimeout=30000");
        await CacheHost.WaitUntilReadyAsync(admin, "inventory", _a, _b);
    }

    public async Task DisposeAsync()
    {
        await _a.DisposeAsync();
        await _b.DisposeAsync();
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task An_invalidation_made_while_redis_was_down_wins_after_it_returns()
    {
        // An earlier write on pod B: Redis holds the tag's expiry and B's fresh copy of the list; A reads that copy.
        _oracle.Set(Key, "Riyadh,Jeddah");
        await _b.Invalidator.InvalidateAsync(Tag);
        Assert.Equal("Riyadh,Jeddah", await _b.Cache.ReadAsync(_oracle, Key, Tag));
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Equal("Riyadh,Jeddah", await _a.Cache.ReadAsync(_oracle, Key, Tag));
        Assert.Equal(1, _oracle.Reads(Key));

        await _container.StopAsync();

        // Jeddah is deleted on pod A and the change committed; A invalidates and reads the new list from Oracle.
        _oracle.Set(Key, "Riyadh");
        await _a.Invalidator.InvalidateAsync(Tag);
        Assert.Equal("Riyadh", await _a.Cache.ReadAsync(_oracle, Key, Tag));

        // Down through several auto-recovery rounds, then back with its data (the development Redis persists to disk).
        await Task.Delay(TimeSpan.FromSeconds(10));
        await _container.StartAsync();

        // Both pods reconnect and A replays its queued invalidation; reads before that go to Oracle and prove nothing.
        Assert.True(
            await Eventually.TrueAsync(
                () => Task.FromResult(Logged(_a, "completed auto-recovery") && Logged(_b, "backplane re-connected")),
                TimeSpan.FromSeconds(30)),
            "The pods did not reconnect and replay within 30 s of Redis returning.");
        await Task.Delay(TimeSpan.FromSeconds(2)); // past the memory copies' 1 s lifetime and the backplane notification

        // Neither pod may serve the list from before the delete. Before the fix it came back from Redis on both pods
        // for the rest of its 10-minute Redis lifetime.
        Assert.Equal("Riyadh", await _a.Cache.ReadAsync(_oracle, Key, Tag));
        Assert.Equal("Riyadh", await _b.Cache.ReadAsync(_oracle, Key, Tag));
    }

    private static bool Logged(CacheHost host, string text) =>
        host.Logs.Lines.Any(line => line.Message.Contains(text, StringComparison.Ordinal));

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
