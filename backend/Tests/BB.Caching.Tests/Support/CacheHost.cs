using System.Collections.Concurrent;
using BB.Application.Caching;
using BB.Redis;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using ZiggyCreatures.Caching.Fusion;

namespace BB.Caching.Tests.Support;

/// <summary>One "pod": a host with <c>AddPlatformCaching</c>, its own memory (L1), Redis from the connection string.</summary>
internal sealed class CacheHost : IAsyncDisposable
{
    private readonly IHost _host;

    private CacheHost(IHost host, CapturingLoggerProvider logs)
    {
        _host = host;
        Logs = logs;
    }

    public CapturingLoggerProvider Logs { get; }

    public IServiceProvider Services => _host.Services;

    public HybridCache Cache => Services.GetRequiredService<HybridCache>();

    public ICacheInvalidator Invalidator => Services.GetRequiredService<ICacheInvalidator>();

    public IFusionCache Fusion => Services.GetRequiredService<IFusionCache>();

    /// <summary>
    /// Connected to Redis on both roles: L2 (cache) and the backplane (coordination). BB.Redis connects with
    /// abortConnect=false, so a host can finish starting before either is up; on a busy machine that takes seconds.
    /// </summary>
    public bool IsConnected
    {
        get
        {
            var connections = Services.GetRequiredService<IRedisConnections>();
            return connections.IsConnected(RedisRole.Cache) && connections.IsConnected(RedisRole.Coordination);
        }
    }

    /// <summary>
    /// Waits until every host is connected to Redis and the service's backplane channel has a subscriber per host, the
    /// state a pod reaches in the background after it starts. A test that compares what pods read must start from it.
    /// </summary>
    public static async Task WaitUntilReadyAsync(IConnectionMultiplexer admin, string serviceName, params CacheHost[] hosts)
    {
        var ready = await Eventually.TrueAsync(
            async () => hosts.All(host => host.IsConnected)
                && (await BackplaneSubscribersAsync(admin, serviceName)) >= hosts.Length,
            TimeSpan.FromSeconds(60));
        Assert.True(ready, $"The {hosts.Length} hosts did not connect to Redis and subscribe to the backplane within 60 s.");
    }

    private static async Task<long> BackplaneSubscribersAsync(IConnectionMultiplexer admin, string serviceName)
    {
        try
        {
            return await CountBackplaneSubscribersAsync(admin, serviceName);
        }
        catch (Exception e) when (e is RedisConnectionException or RedisTimeoutException)
        {
            return 0;   // the admin connection is still connecting too; the caller asks again
        }
    }

    private static async Task<long> CountBackplaneSubscribersAsync(IConnectionMultiplexer admin, string serviceName)
    {
        var database = admin.GetDatabase();
        var channels = (RedisResult[])(await database.ExecuteAsync("PUBSUB", "CHANNELS", $"dev:fusion:{serviceName}*"))!;
        long most = 0;
        foreach (var channel in channels)
        {
            var numsub = (RedisResult[])(await database.ExecuteAsync("PUBSUB", "NUMSUB", (string)channel!))!;
            most = Math.Max(most, (long)numsub[1]);
        }

        return most;
    }

    public static async Task<CacheHost> StartAsync(
        string redisConnectionString,
        string serviceName = "inventory",
        IDictionary<string, string?>? settings = null,
        string environment = "Development")
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environment,
            DisableDefaults = true,
        });
        var logs = new CapturingLoggerProvider();
        builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Debug);
        var configuration = new Dictionary<string, string?>
        {
            ["Redis:Environment"] = "dev",
            ["Redis:Cache:ConnectionString"] = redisConnectionString,
            ["Redis:Coordination:ConnectionString"] = redisConnectionString,
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            configuration[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(configuration);
        builder.Services.AddPlatformCaching(builder.Configuration, serviceName);

        var host = builder.Build();
        await host.StartAsync();
        return new CacheHost(host, logs);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }
}

/// <summary>Stands in for Oracle: values by key, and how often each was read.</summary>
internal sealed class FakeSource
{
    private readonly ConcurrentDictionary<string, string> _values = new();
    private readonly ConcurrentDictionary<string, int> _reads = new();

    public Exception? Fail { get; set; }

    public void Set(string key, string value) => _values[key] = value;

    public int Reads(string key) => _reads.GetValueOrDefault(key);

    public ValueTask<string> ReadAsync(string key)
    {
        _reads.AddOrUpdate(key, 1, (_, count) => count + 1);
        if (Fail is { } failure)
        {
            throw failure;
        }

        return ValueTask.FromResult(_values.GetValueOrDefault(key, "missing"));
    }
}

internal static class CacheExtensions
{
    /// <summary>A cached read through <paramref name="source"/>, the way a read store decorator does it.</summary>
    public static ValueTask<string> ReadAsync(this HybridCache cache, FakeSource source, string key, params string[] tags) =>
        cache.GetOrCreateAsync(key, (source, key), static (state, _) => state.source.ReadAsync(state.key), tags: tags);
}
