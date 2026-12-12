namespace BB.Caching;

/// <summary>
/// The <c>Caching</c> section of appsettings: defaults of every cached read of the service
/// (docs/plans/CACHING-REALTIME-PLAN.md §5 "Defaults"). A call can override durations with <c>HybridCacheEntryOptions</c>.
/// <code>
/// "Caching": {
///   "MemoryDuration": "00:01:00",
///   "DistributedDuration": "00:10:00"
/// }
/// </code>
/// Every value is optional; the defaults below apply.
/// </summary>
public sealed class CachingOptions
{
    public const string SectionName = "Caching";

    /// <summary>
    /// L1 (memory of the pod). Safety net if a backplane message is lost: another pod's copy is at most this old.
    /// Default 60 s.
    /// </summary>
    public TimeSpan MemoryDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// L2 (<c>Redis:Cache</c>), shared by all pods of the service. Bounds staleness after a crash between commit and
    /// invalidation. Default 10 min.
    /// </summary>
    public TimeSpan DistributedDuration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Random extra L1 duration, up to this much, so keys do not expire together on every pod. Default 6 s (10 % of L1).</summary>
    public TimeSpan JitterMaxDuration { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>Serve the last value when the source (Oracle) or Redis fails. Default on.</summary>
    public bool FailSafeEnabled { get; set; } = true;

    /// <summary>How long after its normal expiry a value can still be served by fail-safe. Default 1 h.</summary>
    public TimeSpan FailSafeMaxDuration { get; set; } = TimeSpan.FromHours(1);

    /// <summary>After a fail-safe activation, the stale value is reused this long before the source is tried again. Default 30 s.</summary>
    public TimeSpan FailSafeThrottleDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When a stale value exists, the caller gets it after this long and the factory finishes in the background.
    /// Default 1 s.
    /// </summary>
    public TimeSpan FactorySoftTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest a caller waits for the factory, stale value or not. Default 5 s.</summary>
    public TimeSpan FactoryHardTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The longest a read waits for L2 (Redis) before going on without it. With Redis down a command would otherwise
    /// wait in StackExchange.Redis' reconnect backlog for its full timeout (5 s). Default 500 ms.
    /// </summary>
    public TimeSpan DistributedCacheTimeout { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// After an L2 or backplane error, skip it this long (circuit breaker), so a Redis outage costs one timeout per
    /// period instead of one per read. Default 5 s.
    /// </summary>
    public TimeSpan CircuitBreakerDuration { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Re-send invalidations (backplane messages, L2 expirations) that failed, once Redis is back. Default on.</summary>
    public bool AutoRecovery { get; set; } = true;

    internal IEnumerable<string> Validate()
    {
        static bool Positive(TimeSpan value) => value > TimeSpan.Zero;

        if (!Positive(MemoryDuration))
        {
            yield return $"{SectionName}:{nameof(MemoryDuration)} must be positive.";
        }

        if (!Positive(DistributedDuration))
        {
            yield return $"{SectionName}:{nameof(DistributedDuration)} must be positive.";
        }

        if (MemoryDuration > DistributedDuration)
        {
            yield return $"{SectionName}:{nameof(MemoryDuration)} must not be longer than {nameof(DistributedDuration)}.";
        }

        if (JitterMaxDuration < TimeSpan.Zero || JitterMaxDuration > MemoryDuration)
        {
            yield return $"{SectionName}:{nameof(JitterMaxDuration)} must be between zero and {nameof(MemoryDuration)}.";
        }

        if (FailSafeEnabled && FailSafeMaxDuration < DistributedDuration)
        {
            yield return $"{SectionName}:{nameof(FailSafeMaxDuration)} must not be shorter than {nameof(DistributedDuration)}.";
        }

        if (FailSafeEnabled && !Positive(FailSafeThrottleDuration))
        {
            yield return $"{SectionName}:{nameof(FailSafeThrottleDuration)} must be positive.";
        }

        if (!Positive(FactorySoftTimeout) || !Positive(FactoryHardTimeout) || FactorySoftTimeout > FactoryHardTimeout)
        {
            yield return $"{SectionName}:{nameof(FactorySoftTimeout)} and {nameof(FactoryHardTimeout)} must be positive, soft not longer than hard.";
        }

        if (!Positive(DistributedCacheTimeout))
        {
            yield return $"{SectionName}:{nameof(DistributedCacheTimeout)} must be positive.";
        }

        if (CircuitBreakerDuration < TimeSpan.Zero)
        {
            yield return $"{SectionName}:{nameof(CircuitBreakerDuration)} must not be negative (zero turns it off).";
        }
    }
}
