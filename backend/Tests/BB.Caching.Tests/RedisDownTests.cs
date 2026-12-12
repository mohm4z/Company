using System.Diagnostics;
using BB.Caching.Tests.Support;
using Microsoft.Extensions.Logging;

namespace BB.Caching.Tests;

/// <summary>
/// Redis is never required (docs/plans/CACHING-REALTIME-PLAN.md D10, §5 rule 6, §9): with nothing listening, reads go to the
/// source quickly, memory still caches, tags and versions still work, fail-safe still answers, invalidation does not throw.
/// </summary>
public sealed class RedisDownTests : IAsyncLifetime
{
    // Nothing listens on port 1.
    private const string Unreachable = "127.0.0.1:1,connectTimeout=200";

    private readonly FakeSource _source = new();
    private CacheHost _host = null!;

    // Memory copies outlive every test: a test that reads twice must see the second read come from memory. With Redis
    // unreachable each write also waits for its L2 timeout, so a short lifetime can pass between the two reads on a busy
    // machine. Only the fail-safe test needs an entry to expire; it has its own host with short durations.
    private static readonly Dictionary<string, string?> LongLived = new()
    {
        ["Caching:MemoryDuration"] = "00:10:00",
        ["Caching:DistributedDuration"] = "00:10:00",
        ["Caching:JitterMaxDuration"] = "00:00:00",
    };

    private static readonly Dictionary<string, string?> ShortLived = new()
    {
        ["Caching:MemoryDuration"] = "00:00:00.300",
        ["Caching:DistributedDuration"] = "00:00:00.300",
        ["Caching:JitterMaxDuration"] = "00:00:00",
    };

    public async Task InitializeAsync() => _host = await CacheHost.StartAsync(Unreachable, settings: LongLived);

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Reads_come_from_the_source_without_waiting_for_redis()
    {
        _source.Set("warehouse:v1:1", "Riyadh");

        var clock = Stopwatch.StartNew();
        var first = await _host.Cache.ReadAsync(_source, "warehouse:v1:1");
        var firstTook = clock.Elapsed;
        for (var i = 2; i <= 20; i++)
        {
            await _host.Cache.ReadAsync(_source, $"warehouse:v1:{i}");
        }

        Assert.Equal("Riyadh", first);
        // At most one L2 timeout (500 ms), then the circuit breaker skips Redis.
        Assert.True(firstTook < TimeSpan.FromSeconds(2), $"First read took {firstTook}.");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"20 reads took {clock.Elapsed}.");
    }

    [Fact]
    public async Task Memory_still_caches_hits()
    {
        _source.Set("warehouse:v1:1", "Riyadh");

        await _host.Cache.ReadAsync(_source, "warehouse:v1:1");
        var second = await _host.Cache.ReadAsync(_source, "warehouse:v1:1");

        Assert.Equal("Riyadh", second);
        Assert.Equal(1, _source.Reads("warehouse:v1:1"));
    }

    [Fact]
    public async Task Invalidating_a_tag_makes_the_next_read_go_to_the_source()
    {
        _source.Set("warehouse:v1:1", "Riyadh");
        await _host.Cache.ReadAsync(_source, "warehouse:v1:1", "inventory:warehouses");
        _source.Set("warehouse:v1:1", "Jeddah");

        var invalidating = Stopwatch.StartNew();
        await _host.Invalidator.InvalidateAsync("inventory:warehouses");
        invalidating.Stop();
        var after = await _host.Cache.ReadAsync(_source, "warehouse:v1:1", "inventory:warehouses");

        Assert.Equal("Jeddah", after);
        Assert.Equal(2, _source.Reads("warehouse:v1:1"));
        Assert.True(invalidating.Elapsed < TimeSpan.FromSeconds(2), $"Invalidation took {invalidating.Elapsed}.");
    }

    [Fact]
    public async Task Another_tag_leaves_the_entry_alone()
    {
        _source.Set("warehouse:v1:1", "Riyadh");
        await _host.Cache.ReadAsync(_source, "warehouse:v1:1", "inventory:warehouses");

        await _host.Invalidator.InvalidateAsync("sales:warehouses");
        await _host.Cache.ReadAsync(_source, "warehouse:v1:1", "inventory:warehouses");

        Assert.Equal(1, _source.Reads("warehouse:v1:1"));
    }

    [Fact]
    public async Task A_new_key_version_is_a_separate_entry()
    {
        _source.Set("warehouse:v1:1", "old shape");
        _source.Set("warehouse:v2:1", "new shape");

        var v1 = await _host.Cache.ReadAsync(_source, CacheKey.For("warehouse", 1, "1"));
        var v2 = await _host.Cache.ReadAsync(_source, CacheKey.For("warehouse", 2, "1"));

        Assert.Equal("old shape", v1);
        Assert.Equal("new shape", v2);
        Assert.Equal(1, _source.Reads("warehouse:v2:1"));
    }

    [Fact]
    public async Task Fail_safe_serves_the_last_value_when_the_source_fails()
    {
        await using var host = await CacheHost.StartAsync(Unreachable, settings: ShortLived);
        _source.Set("warehouse:v1:1", "Riyadh");
        await host.Cache.ReadAsync(_source, "warehouse:v1:1");
        await Task.Delay(500);   // past the 300 ms duration
        _source.Fail = new InvalidOperationException("ORA-12541: no listener");

        var value = await host.Cache.ReadAsync(_source, "warehouse:v1:1");

        Assert.Equal("Riyadh", value);
        Assert.Equal(2, _source.Reads("warehouse:v1:1"));
        // Rule 7: the factory error and the fail-safe activation are warnings.
        Assert.Contains(host.Logs.AtLeast(LogLevel.Warning), line => line.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Without_a_last_value_the_source_error_reaches_the_caller()
    {
        _source.Fail = new InvalidOperationException("ORA-12541: no listener");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _host.Cache.ReadAsync(_source, "warehouse:v1:9"));
    }
}
