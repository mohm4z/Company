namespace BB.Redis;

/// <summary>
/// The <c>{env}:</c> prefix on every key and pub/sub channel, and the shapes of the platform's keys
/// (docs/plans/CACHING-REALTIME-PLAN.md §4 "Configuration"). Pub/sub ignores database numbers, so the prefix is the only
/// isolation between environments that share a server. Build every key and channel through this class.
/// </summary>
public sealed class RedisKeyspace
{
    public RedisKeyspace(string environment)
    {
        Environment = Segment(environment, nameof(environment));
    }

    /// <summary>The prefix value, e.g. <c>dev</c>.</summary>
    public string Environment { get; }

    /// <summary><c>{env}:{part}:{part}…</c>, e.g. <c>Key("bff", "refresh", fingerprint, "lock")</c>.</summary>
    public string Key(params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0)
        {
            throw new ArgumentException("A key needs at least one part after the environment.", nameof(parts));
        }

        return string.Join(':', [Environment, .. parts.Select(part => Segment(part, nameof(parts)))]);
    }

    /// <summary>A pub/sub channel name: the same shape as <see cref="Key"/>.</summary>
    public string Channel(params string[] parts) => Key(parts);

    /// <summary>
    /// <c>{env}:cache:{service}:</c>: prefix of a service's L2 cache entries (the <c>InstanceName</c> of its distributed
    /// cache), so a full key reads <c>{env}:cache:{service}:{entity}:v{n}:{id}</c>.
    /// </summary>
    public string CachePrefix(string service) => Key("cache", service) + ":";

    /// <summary><c>{env}:cache:{service}:{entity}:v{version}:{id}</c>, e.g. <c>dev:cache:inventory:warehouse:v1:6f0c…</c>.</summary>
    public string CacheKey(string service, string entity, int version, string id)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        return Key("cache", service, entity, $"v{version}", id);
    }

    /// <summary><c>{env}:fusion:{service}</c>: the FusionCache backplane channel of one service.</summary>
    public string FusionBackplaneChannel(string service) => Channel("fusion", service);

    /// <summary><c>{env}:signalr</c>: the SignalR backplane <c>ChannelPrefix</c>.</summary>
    public string SignalRChannelPrefix => Channel("signalr");

    /// <summary><c>{env}:dp:{app}</c>: a Data Protection key ring (<c>web-bff</c>, <c>identity</c>). Never shared between apps.</summary>
    public string DataProtectionKey(string app) => Key("dp", app);

    /// <summary><c>{env}:ratelimit:{policy}:{partition}:{window}</c>.</summary>
    public string RateLimitKey(string policy, string partition, long window) =>
        Key("ratelimit", policy, partition, window.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>A part must be non-empty and contain no <c>:</c> (the separator) and no white space.</summary>
    private static string Segment(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Contains(':') || value.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException($"Key part '{value}' must not contain ':' or white space.", parameterName);
        }

        return value;
    }
}
