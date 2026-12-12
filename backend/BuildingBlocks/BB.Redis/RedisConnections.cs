using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace BB.Redis;

/// <summary>
/// The platform's Redis connections: one <see cref="IConnectionMultiplexer"/> per role, shared by the whole process
/// (docs/plans/CACHING-REALTIME-PLAN.md §4). Both are created at startup in the background
/// (<see cref="RedisConnectionStarter"/>) with <c>abortConnect=false</c>: the process starts while Redis is down and the
/// multiplexers keep reconnecting. Never dispose them; the container does on shutdown.
/// </summary>
public interface IRedisConnections
{
    /// <summary><c>Redis:Cache</c>: evictable L2 cache entries.</summary>
    IConnectionMultiplexer Cache { get; }

    /// <summary><c>Redis:Coordination</c>: backplanes, Data Protection keys, locks, counters.</summary>
    IConnectionMultiplexer Coordination { get; }

    IConnectionMultiplexer Get(RedisRole role);

    /// <summary>
    /// True when <paramref name="role"/>'s multiplexer exists and is connected. Never blocks: false while the background
    /// start is still creating it (first connect attempt up to 5 s) or while it reconnects. For request paths that answer
    /// "unavailable" at once instead of waiting for Redis (Web.Bff refresh, rate limits, Data Protection ring).
    /// </summary>
    bool IsConnected(RedisRole role);

    /// <summary>
    /// A <b>separate</b> multiplexer on <paramref name="role"/>'s server, with the platform settings (<c>abortConnect=false</c>,
    /// client name <c>{process}-{purpose}</c>) and every pub/sub channel prefixed with <paramref name="channelPrefix"/>
    /// (build it with <see cref="RedisKeyspace"/>). For a library that creates, owns and disposes its own connection and
    /// names its channels itself: SignalR's Redis backplane in Notification. The caller disposes it.
    /// </summary>
    Task<IConnectionMultiplexer> ConnectSeparateAsync(RedisRole role, string purpose, string channelPrefix, TextWriter? log = null);
}

internal sealed class RedisConnections : IRedisConnections, IDisposable
{
    private readonly Dictionary<RedisRole, Lazy<IConnectionMultiplexer>> _multiplexers;
    private readonly Func<RedisRole, string> _connectionStrings;

    public RedisConnections(IOptions<RedisOptions> options, ILoggerFactory loggerFactory)
    {
        _connectionStrings = role => options.Value.For(role).ConnectionString!;
        var logger = loggerFactory.CreateLogger(RedisLog.Category);
        _multiplexers = Enum.GetValues<RedisRole>().ToDictionary(
            role => role,
            role => new Lazy<IConnectionMultiplexer>(
                () => Connect(role, options.Value.For(role).ConnectionString!, new RedisConnectionMonitor(role, logger)),
                LazyThreadSafetyMode.ExecutionAndPublication));
    }

    public IConnectionMultiplexer Cache => Get(RedisRole.Cache);

    public IConnectionMultiplexer Coordination => Get(RedisRole.Coordination);

    public IConnectionMultiplexer Get(RedisRole role) => _multiplexers[role].Value;

    public bool IsConnected(RedisRole role) => _multiplexers[role] is { IsValueCreated: true } lazy && lazy.Value.IsConnected;

    public async Task<IConnectionMultiplexer> ConnectSeparateAsync(RedisRole role, string purpose, string channelPrefix, TextWriter? log = null) =>
        await ConnectionMultiplexer.ConnectAsync(ConfigureSeparate(role, _connectionStrings(role), purpose, channelPrefix), log);

    /// <summary>StackExchange.Redis settings from the connection string, with the platform's fixed values on top.</summary>
    internal static ConfigurationOptions Configure(RedisRole role, string connectionString)
    {
        var configuration = ConfigurationOptions.Parse(connectionString);
        // Start (and keep retrying) while Redis is down: Redis outages degrade, they never stop a pod (D10).
        configuration.AbortOnConnectFail = false;
        // Who is connected, in CLIENT LIST / RedisInsight: e.g. "Inventory.Api-cache".
        configuration.ClientName ??= $"{AppDomain.CurrentDomain.FriendlyName}-{role.ToString().ToLowerInvariant()}";
        if (role == RedisRole.Cache)
        {
            // An evictable cache: while disconnected, fail commands at once instead of queueing them in the reconnect
            // backlog for the whole timeout (5 s). BB.Caching then reads from the source; a cache write is simply skipped.
            // Coordination keeps the default backlog: its writes (backplane, locks) should survive a short reconnect.
            configuration.BacklogPolicy = BacklogPolicy.FailFast;
        }

        return configuration;
    }

    /// <summary><see cref="Configure"/>, plus a client name for <paramref name="purpose"/> and a prefix on every channel.</summary>
    internal static ConfigurationOptions ConfigureSeparate(RedisRole role, string connectionString, string purpose, string channelPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelPrefix);
        var named = ConfigurationOptions.Parse(connectionString).ClientName is not null;
        var configuration = Configure(role, connectionString);
        if (!named)
        {
            configuration.ClientName = $"{AppDomain.CurrentDomain.FriendlyName}-{purpose}";
        }

        configuration.ChannelPrefix = RedisChannel.Literal(channelPrefix);
        return configuration;
    }

    private static IConnectionMultiplexer Connect(RedisRole role, string connectionString, RedisConnectionMonitor monitor)
    {
        // With abortConnect=false this returns after the first attempt (connectTimeout, 5 s by default), connected or not.
        var multiplexer = ConnectionMultiplexer.Connect(Configure(role, connectionString));
        monitor.Attach(multiplexer);
        return multiplexer;
    }

    public void Dispose()
    {
        foreach (var multiplexer in _multiplexers.Values.Where(lazy => lazy.IsValueCreated))
        {
            multiplexer.Value.Dispose();
        }
    }
}
