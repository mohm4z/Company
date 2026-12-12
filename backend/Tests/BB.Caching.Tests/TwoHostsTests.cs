using BB.Caching.Tests.Support;
using BB.Redis;

namespace BB.Caching.Tests;

/// <summary>
/// Two pods of one service on one Redis (docs/plans/CACHING-REALTIME-PLAN.md §5, §9): L2 is shared, and an invalidation on
/// pod A evicts pod B's memory copy through the backplane. Needs Docker (Testcontainers).
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class TwoHostsTests(RedisContainerFixture redis) : IAsyncLifetime
{
    private const string Tag = "inventory:warehouses";

    private readonly FakeSource _oracle = new();
    private readonly string _key = CacheKey.For("warehouse", 1, Guid.NewGuid());
    private CacheHost _a = null!;
    private CacheHost _b = null!;

    public async Task InitializeAsync()
    {
        _a = await CacheHost.StartAsync(redis.ConnectionString);
        _b = await CacheHost.StartAsync(redis.ConnectionString);
        // Both pods subscribed to the service's backplane channel before the test starts.
        Assert.True(
            await Eventually.TrueAsync(async () => (await redis.ChannelsAsync("dev:fusion:inventory*")).Values.Any(count => count >= 2), TimeSpan.FromSeconds(10)),
            "The two hosts did not subscribe to the backplane.");
    }

    public async Task DisposeAsync()
    {
        await _a.DisposeAsync();
        await _b.DisposeAsync();
    }

    [Fact]
    public async Task Pod_B_reads_pod_As_value_from_redis()
    {
        _oracle.Set(_key, "Riyadh");

        await _a.Cache.ReadAsync(_oracle, _key, Tag);
        var onB = await _b.Cache.ReadAsync(_oracle, _key, Tag);

        Assert.Equal("Riyadh", onB);
        Assert.Equal(1, _oracle.Reads(_key));
    }

    [Fact]
    public async Task A_write_on_pod_A_evicts_pod_Bs_memory_copy()
    {
        _oracle.Set(_key, "Riyadh");
        await _a.Cache.ReadAsync(_oracle, _key, Tag);
        await _b.Cache.ReadAsync(_oracle, _key, Tag);

        // The change is committed on A. Until A invalidates, B keeps answering from its memory.
        _oracle.Set(_key, "Jeddah");
        Assert.Equal("Riyadh", await _b.Cache.ReadAsync(_oracle, _key, Tag));

        await _a.Invalidator.InvalidateAsync(Tag);

        Assert.True(
            await Eventually.TrueAsync(async () => await _b.Cache.ReadAsync(_oracle, _key, Tag) == "Jeddah", TimeSpan.FromSeconds(2)),
            "Pod B still served the old value 2 s after pod A's invalidation.");
        Assert.Equal("Jeddah", await _a.Cache.ReadAsync(_oracle, _key, Tag));
    }

    [Fact]
    public async Task Entries_and_tags_in_redis_carry_the_environment_and_service_prefix()
    {
        var id = Guid.NewGuid();
        var key = CacheKey.For("warehouse", 1, id);
        _oracle.Set(key, "Riyadh");

        await _a.Cache.ReadAsync(_oracle, key, Tag);
        await _a.Invalidator.InvalidateAsync(Tag);

        var expected = new RedisKeyspace("dev").CacheKey("inventory", "warehouse", 1, id.ToString("N"));
        // FusionCache appends its wire-format marker after the key.
        Assert.Contains(redis.Keys("dev:cache:inventory:warehouse:*"), stored => stored.StartsWith(expected + ":", StringComparison.Ordinal));
        Assert.Contains(redis.Keys("dev:cache:inventory:*"), stored => stored.Contains(Tag, StringComparison.Ordinal));
        Assert.All(redis.Keys("*"), stored => Assert.StartsWith("dev:", stored));
        Assert.Contains((await redis.ChannelsAsync("*")).Keys, channel => channel.StartsWith("dev:fusion:inventory", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_service_has_its_own_entries()
    {
        _oracle.Set(_key, "Riyadh");
        await _a.Cache.ReadAsync(_oracle, _key, Tag);
        await using var sales = await CacheHost.StartAsync(redis.ConnectionString, serviceName: "sales");

        await sales.Cache.ReadAsync(_oracle, _key, "sales:warehouses");

        Assert.Equal(2, _oracle.Reads(_key));
    }
}
