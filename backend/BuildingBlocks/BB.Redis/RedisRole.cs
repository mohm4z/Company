namespace BB.Redis;

/// <summary>The two Redis roles (docs/plans/CACHING-REALTIME-PLAN.md §4 "Roles", decision D9). The split follows behaviour.</summary>
public enum RedisRole
{
    /// <summary><c>Redis:Cache</c>: evictable, no persistence. Losing it only makes reads slower until warm again.</summary>
    Cache,

    /// <summary>
    /// <c>Redis:Coordination</c>: <c>noeviction</c> + AOF. FusionCache and SignalR backplanes, Data Protection key rings,
    /// BFF refresh locks, rate-limit counters.
    /// </summary>
    Coordination,
}
