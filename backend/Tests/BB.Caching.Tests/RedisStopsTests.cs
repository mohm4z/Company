using System.Diagnostics;
using BB.Caching.Tests.Support;

namespace BB.Caching.Tests;

/// <summary>Redis stops while the service runs (docs/plans/CACHING-REALTIME-PLAN.md §9): reads keep working from memory and the source.</summary>
public sealed class RedisStopsTests : IAsyncLifetime
{
    private readonly RedisContainerFixture _redis = new();
    private readonly FakeSource _oracle = new();
    private CacheHost _host = null!;

    public async Task InitializeAsync()
    {
        await _redis.InitializeAsync();
        _host = await CacheHost.StartAsync(_redis.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await _redis.DisposeAsync();
    }

    [Fact]
    public async Task Reads_still_answer_after_redis_stopped()
    {
        _oracle.Set("warehouses:v1:all", "Riyadh,Jeddah");
        _oracle.Set("warehouse:v1:1", "Riyadh");
        await _host.Cache.ReadAsync(_oracle, "warehouses:v1:all", "inventory:warehouses");

        await _redis.StopAsync();

        var clock = Stopwatch.StartNew();
        var cached = await _host.Cache.ReadAsync(_oracle, "warehouses:v1:all", "inventory:warehouses");
        var fresh = await _host.Cache.ReadAsync(_oracle, "warehouse:v1:1", "inventory:warehouses");
        await _host.Invalidator.InvalidateAsync("inventory:warehouses");
        var afterInvalidation = await _host.Cache.ReadAsync(_oracle, "warehouses:v1:all", "inventory:warehouses");
        clock.Stop();

        Assert.Equal("Riyadh,Jeddah", cached);
        Assert.Equal("Riyadh", fresh);
        Assert.Equal("Riyadh,Jeddah", afterInvalidation);
        Assert.Equal(2, _oracle.Reads("warehouses:v1:all"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Reads with Redis stopped took {clock.Elapsed}.");
    }
}
