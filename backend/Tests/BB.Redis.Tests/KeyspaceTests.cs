using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BB.Redis.Tests;

/// <summary>The key and channel shapes of docs/plans/CACHING-REALTIME-PLAN.md §4 "Configuration".</summary>
public class KeyspaceTests
{
    private readonly RedisKeyspace _keys = new("dev");

    [Fact]
    public void Cache_key() =>
        Assert.Equal("dev:cache:inventory:warehouse:v1:6f0c", _keys.CacheKey("inventory", "warehouse", 1, "6f0c"));

    [Fact]
    public void Cache_prefix_of_a_service_ends_with_the_separator() =>
        Assert.Equal("dev:cache:inventory:", _keys.CachePrefix("inventory"));

    [Fact]
    public void Fusion_backplane_channel() =>
        Assert.Equal("dev:fusion:inventory", _keys.FusionBackplaneChannel("inventory"));

    [Fact]
    public void SignalR_channel_prefix() =>
        Assert.Equal("dev:signalr", _keys.SignalRChannelPrefix);

    [Theory]
    [InlineData("web-bff", "dev:dp:web-bff")]
    [InlineData("identity", "dev:dp:identity")]
    public void Data_protection_key_ring(string app, string expected) =>
        Assert.Equal(expected, _keys.DataProtectionKey(app));

    [Fact]
    public void Bff_keys() =>
        Assert.Equal("dev:bff:refresh:ab12cd:lock", _keys.Key("bff", "refresh", "ab12cd", "lock"));

    [Fact]
    public void Rate_limit_key() =>
        Assert.Equal("dev:ratelimit:sign-in:10.0.0.1:29123456", _keys.RateLimitKey("sign-in", "10.0.0.1", 29_123_456));

    [Fact]
    public void Channels_have_the_prefix_too() =>
        Assert.Equal("dev:bff:refresh-done", _keys.Channel("bff", "refresh-done"));

    [Fact]
    public void Every_key_starts_with_the_environment()
    {
        var prod = new RedisKeyspace("prod");

        Assert.All(
            new[] { prod.CacheKey("sales", "warehouse", 2, "1"), prod.FusionBackplaneChannel("sales"), prod.SignalRChannelPrefix, prod.DataProtectionKey("identity") },
            key => Assert.StartsWith("prod:", key, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a:b")]
    [InlineData("a b")]
    public void A_part_with_a_separator_or_white_space_is_rejected(string part) =>
        Assert.ThrowsAny<ArgumentException>(() => _keys.Key("cache", part));

    [Fact]
    public void A_key_needs_a_part_after_the_environment() =>
        Assert.Throws<ArgumentException>(() => _keys.Key());

    [Fact]
    public void Cache_versions_start_at_one() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => _keys.CacheKey("inventory", "warehouse", 0, "1"));

    [Fact]
    public void The_registered_keyspace_uses_the_configured_environment()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Redis:Environment"] = "staging",
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
        services.AddPlatformRedis(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Equal("staging:signalr", provider.GetRequiredService<RedisKeyspace>().SignalRChannelPrefix);
    }
}
