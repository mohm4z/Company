using StackExchange.Redis;
using Testcontainers.Redis;

namespace BB.Caching.Tests.Support;

/// <summary>A throw-away Valkey (the development image) shared by the tests of one collection. Needs Docker.</summary>
public sealed class RedisContainerFixture : IAsyncLifetime
{
    public const string Image = "valkey/valkey:9.2.2-alpine";

    private readonly RedisContainer _container = new RedisBuilder(Image).Build();

    public string ConnectionString => _container.GetConnectionString();

    public IConnectionMultiplexer Admin { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        Admin = await ConnectionMultiplexer.ConnectAsync(ConnectionString + ",allowAdmin=true,abortConnect=false,connectTimeout=30000");
    }

    public Task StopAsync() => _container.StopAsync();

    public async Task DisposeAsync()
    {
        await Admin.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>Keys matching <paramref name="pattern"/> (SCAN).</summary>
    public IReadOnlyList<string> Keys(string pattern) =>
        [.. Admin.GetServers().Single().Keys(pattern: pattern).Select(key => key.ToString())];

    /// <summary>Active pub/sub channels matching <paramref name="pattern"/> and their subscriber counts.</summary>
    public async Task<IReadOnlyDictionary<string, long>> ChannelsAsync(string pattern)
    {
        var database = Admin.GetDatabase();
        var channels = (RedisResult[])(await database.ExecuteAsync("PUBSUB", "CHANNELS", pattern))!;
        var counts = new Dictionary<string, long>();
        foreach (var channel in channels)
        {
            var numsub = (RedisResult[])(await database.ExecuteAsync("PUBSUB", "NUMSUB", (string)channel!))!;
            counts[(string)channel!] = (long)numsub[1];
        }

        return counts;
    }
}

[CollectionDefinition(Name)]
public sealed class RedisCollection : ICollectionFixture<RedisContainerFixture>
{
    public const string Name = "redis";
}

internal static class Eventually
{
    /// <summary>Polls <paramref name="condition"/> until it holds or <paramref name="timeout"/> passes.</summary>
    public static async Task<bool> TrueAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(25);
        }

        return await condition();
    }
}
