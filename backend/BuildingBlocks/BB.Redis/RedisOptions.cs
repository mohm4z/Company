namespace BB.Redis;

/// <summary>
/// The <c>Redis</c> section of appsettings (docs/plans/CACHING-REALTIME-PLAN.md §4 "Configuration"):
/// <code>
/// "Redis": {
///   "Environment": "dev",
///   "Cache":        { "ConnectionString": "localhost:6379,password=..." },
///   "Coordination": { "ConnectionString": "localhost:6379,password=..." }
/// }
/// </code>
/// Outside Development every value is required and each connection string needs a password. In Development missing
/// values default to <see cref="DevelopmentEnvironment"/> and <see cref="DevelopmentConnectionString"/>.
/// </summary>
public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    public const string DevelopmentEnvironment = "dev";

    public const string DevelopmentConnectionString = "localhost:6379";

    /// <summary>
    /// First part of every key and pub/sub channel (<c>{Environment}:…</c>, see <see cref="RedisKeyspace"/>): lower case
    /// letters, digits and hyphens, e.g. <c>dev</c>, <c>staging</c>, <c>prod</c>. Pub/sub ignores database numbers, so
    /// this prefix is the only isolation between environments sharing a server.
    /// </summary>
    public string? Environment { get; set; }

    /// <summary>Evictable, not persisted: BB.Caching's L2 entries.</summary>
    public RedisRoleOptions Cache { get; set; } = new();

    /// <summary>No eviction, persisted: backplanes, Data Protection keys, refresh locks, rate-limit counters.</summary>
    public RedisRoleOptions Coordination { get; set; } = new();

    internal RedisRoleOptions For(RedisRole role) => role switch
    {
        RedisRole.Cache => Cache,
        RedisRole.Coordination => Coordination,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}

public sealed class RedisRoleOptions
{
    /// <summary>
    /// A StackExchange.Redis connection string, e.g. <c>localhost:6379,password=…</c> or, with Sentinel,
    /// <c>sentinel-0:26379,sentinel-1:26379,sentinel-2:26379,serviceName=company-redis,password=…,ssl=true</c>.
    /// <c>abortConnect</c> is always forced to <c>false</c> (a pod starts while Redis is down). Never logged.
    /// </summary>
    public string? ConnectionString { get; set; }
}
