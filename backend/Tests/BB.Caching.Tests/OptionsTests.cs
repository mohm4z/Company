using System.Globalization;
using BB.Application.Caching;
using BB.Caching.Tests.Support;
using BB.Redis;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ZiggyCreatures.Caching.Fusion;
using ZiggyCreatures.Caching.Fusion.MicrosoftHybridCache;

namespace BB.Caching.Tests;

/// <summary>docs/plans/CACHING-REALTIME-PLAN.md §5 "Defaults" and the registration.</summary>
public sealed class OptionsTests
{
    private const string Unreachable = "127.0.0.1:1,connectTimeout=200";

    [Fact]
    public void Defaults_are_the_plans()
    {
        var options = new CachingOptions();

        Assert.Equal(TimeSpan.FromSeconds(60), options.MemoryDuration);
        Assert.Equal(TimeSpan.FromMinutes(10), options.DistributedDuration);
        Assert.Equal(TimeSpan.FromSeconds(6), options.JitterMaxDuration);
        Assert.True(options.FailSafeEnabled);
        Assert.Equal(TimeSpan.FromHours(1), options.FailSafeMaxDuration);
        Assert.Equal(TimeSpan.FromSeconds(30), options.FailSafeThrottleDuration);
        Assert.Equal(TimeSpan.FromSeconds(1), options.FactorySoftTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), options.FactoryHardTimeout);
        Assert.True(options.AutoRecovery);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void FusionCache_gets_the_prefix_the_channel_and_the_defaults()
    {
        var options = new FusionCacheOptions();

        DependencyInjection.Configure(options, new CachingOptions(), new RedisKeyspace("staging"), "inventory");

        Assert.Equal("staging:cache:inventory:", options.CacheKeyPrefix);
        Assert.Equal("staging:fusion:inventory", options.BackplaneChannelPrefix);
        Assert.Equal(CacheKeyModifierMode.Suffix, options.DistributedCacheKeyModifierMode);
        Assert.True(options.EnableAutoRecovery);
        var entry = options.DefaultEntryOptions;
        Assert.Equal(TimeSpan.FromSeconds(60), entry.Duration);
        Assert.Equal(TimeSpan.FromMinutes(10), entry.DistributedCacheDuration);
        Assert.Equal(TimeSpan.FromSeconds(6), entry.JitterMaxDuration);
        Assert.True(entry.IsFailSafeEnabled);
        Assert.Equal(TimeSpan.FromHours(1), entry.FailSafeMaxDuration);
        Assert.Equal(TimeSpan.FromSeconds(30), entry.FailSafeThrottleDuration);
        Assert.Equal(TimeSpan.FromSeconds(1), entry.FactorySoftTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), entry.FactoryHardTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(500), entry.DistributedCacheHardTimeout);
    }

    [Theory]
    [InlineData("00:10:00", 1440)]  // FusionCache's own 1 day, now also in memory
    [InlineData("3.00:00:00", 4320)] // never shorter than the entries they expire
    public void Tag_entries_live_as_long_in_memory_as_in_redis(string distributed, int expectedMinutes)
    {
        var options = new FusionCacheOptions();
        var caching = new CachingOptions { DistributedDuration = TimeSpan.Parse(distributed, CultureInfo.InvariantCulture) };

        DependencyInjection.Configure(options, caching, new RedisKeyspace("dev"), "inventory");

        var tags = options.TagsDefaultEntryOptions;
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), tags.Duration);
        Assert.Equal(tags.Duration, tags.DistributedCacheDuration);
        Assert.True(tags.FailSafeMaxDuration >= tags.Duration);
    }

    [Fact]
    public async Task The_caching_section_overrides_the_defaults()
    {
        await using var host = await CacheHost.StartAsync(Unreachable, settings: new Dictionary<string, string?>
        {
            ["Caching:MemoryDuration"] = "00:00:10",
            ["Caching:FailSafeEnabled"] = "false",
        });

        var options = host.Services.GetRequiredService<IOptions<CachingOptions>>().Value;
        Assert.Equal(TimeSpan.FromSeconds(10), options.MemoryDuration);
        Assert.False(options.FailSafeEnabled);
        Assert.Equal(TimeSpan.FromSeconds(10), host.Fusion.DefaultEntryOptions.Duration);
        Assert.False(host.Fusion.DefaultEntryOptions.IsFailSafeEnabled);
    }

    [Theory]
    [InlineData("Caching:MemoryDuration", "00:20:00")]          // longer than L2
    [InlineData("Caching:DistributedDuration", "00:00:00")]
    [InlineData("Caching:FactorySoftTimeout", "00:00:10")]      // longer than the hard timeout
    [InlineData("Caching:FailSafeMaxDuration", "00:01:00")]     // shorter than L2
    [InlineData("Caching:JitterMaxDuration", "-00:00:01")]
    public async Task Invalid_settings_stop_the_start(string key, string value)
    {
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            CacheHost.StartAsync(Unreachable, settings: new Dictionary<string, string?> { [key] = value }));

        Assert.Contains(key.Split(':')[1], exception.Message);
    }

    [Fact]
    public void Code_gets_HybridCache_backed_by_FusionCache_and_the_invalidator()
    {
        var services = Services("inventory");
        using var provider = services.BuildServiceProvider();

        Assert.IsType<FusionHybridCache>(provider.GetRequiredService<HybridCache>());
        Assert.IsType<HybridCacheInvalidator>(provider.GetRequiredService<ICacheInvalidator>());
        // BB.Redis came along (idempotent).
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRedisConnections));
    }

    [Fact]
    public void Registering_twice_for_the_same_service_is_harmless_but_a_second_service_is_refused()
    {
        var services = Services("inventory");
        var count = services.Count;
        var configuration = new ConfigurationBuilder().Build();

        services.AddPlatformCaching(configuration, "inventory");
        Assert.Equal(count, services.Count);

        Assert.Throws<InvalidOperationException>(() => services.AddPlatformCaching(configuration, "sales"));
    }

    [Theory]
    [InlineData("Inventory")]
    [InlineData("inventory:x")]
    [InlineData("1nventory")]
    [InlineData(" ")]
    public void Service_names_are_lower_case_key_parts(string serviceName)
    {
        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection().AddPlatformCaching(new ConfigurationBuilder().Build(), serviceName));
    }

    private static ServiceCollection Services(string serviceName)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new TestEnvironment());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Redis:Cache:ConnectionString"] = Unreachable,
            ["Redis:Coordination:ConnectionString"] = Unreachable,
        }).Build();
        services.AddPlatformCaching(configuration, serviceName);
        return services;
    }

    private sealed class TestEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";

        public string ApplicationName { get; set; } = "tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
