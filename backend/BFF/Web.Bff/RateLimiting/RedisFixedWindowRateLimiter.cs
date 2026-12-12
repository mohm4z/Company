using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using BB.Redis;
using StackExchange.Redis;

namespace Web.Bff.RateLimiting;

/// <summary>
/// Counts requests of fixed windows in the Coordination Redis, so a limit holds across every Web.Bff pod
/// (docs/plans/CACHING-REALTIME-PLAN.md §8 "Rate limiting"). One Lua script per request: the window comes from the Redis
/// server's clock (all pods agree on it), then <c>INCRBY</c> + <c>PEXPIRE</c> on
/// <c>{env}:ratelimit:{policy}:{partition}:{window}</c>. The partition (client IP or user id) is stored as the first 16
/// hex characters of its SHA-256: no IP address in a key. When Redis is unavailable each pod falls back to its own
/// in-memory fixed window (the previous behaviour), logged once per outage.
/// </summary>
public sealed partial class RedisRateLimitStore(IRedisConnections redis, RedisKeyspace keyspace, TimeProvider time, ILogger<RedisRateLimitStore> logger)
{
    private static readonly LuaScript CountScript = LuaScript.Prepare(
        """
        local now = redis.call('TIME')
        local ms = tonumber(now[1]) * 1000 + math.floor(tonumber(now[2]) / 1000)
        local window = tonumber(@window)
        local key = @prefix .. math.floor(ms / window)
        local count = redis.call('INCRBY', key, tonumber(@permits))
        if count == tonumber(@permits) then redis.call('PEXPIRE', key, window) end
        return {count, window - (ms % window)}
        """);

    private int _fallingBack;

    /// <summary>A limiter of <paramref name="policy"/> for one partition (one per partition key, cached by the middleware).</summary>
    public RateLimiter CreateLimiter(string policy, string partition, int permitLimit, TimeSpan window) =>
        new RedisFixedWindowRateLimiter(this, policy, Hash(partition), permitLimit, window, time);

    /// <summary>The count of the current window after adding <paramref name="permits"/>, or null when Redis is unavailable.</summary>
    internal async Task<(long Count, TimeSpan UntilReset)?> CountAsync(string policy, string partition, int permits, TimeSpan window)
    {
        try
        {
            if (!redis.IsConnected(RedisRole.Coordination))
            {
                FallBack(null);
                return null;
            }

            var result = (RedisResult[])(await redis.Coordination.GetDatabase().ScriptEvaluateAsync(CountScript, new
            {
                prefix = keyspace.Key("ratelimit", policy, partition) + ":",
                window = (long)window.TotalMilliseconds,
                permits,
            }))!;

            if (Interlocked.Exchange(ref _fallingBack, 0) == 1)
            {
                LogShared();
            }

            return ((long)result[0], TimeSpan.FromMilliseconds((long)result[1]));
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            FallBack(ex);
            return null;
        }
    }

    private void FallBack(Exception? exception)
    {
        if (Interlocked.Exchange(ref _fallingBack, 1) == 0)
        {
            LogFallingBack(exception);
        }
    }

    private static string Hash(string partition) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(partition)))[..16];

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "Rate limiting: Coordination Redis unavailable, limits are counted per pod until it is back")]
    private partial void LogFallingBack(Exception? exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Rate limiting: Coordination Redis back, limits are counted across pods again")]
    private partial void LogShared();
}

/// <summary>
/// One partition's limiter. The middleware first tries the synchronous <see cref="AttemptAcquireCore"/>, which never
/// decides here (it would need Redis), then awaits <see cref="AcquireAsyncCore"/>. Never queues.
/// </summary>
internal sealed class RedisFixedWindowRateLimiter : RateLimiter
{
    private static readonly RateLimitLease NotDecided = new Lease(false, null);
    private static readonly RateLimitLease Acquired = new Lease(true, null);

    private readonly RedisRateLimitStore _store;
    private readonly string _policy;
    private readonly string _partition;
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _time;
    private readonly FixedWindowRateLimiter _local;
    private long _lastUsed;
    private int _inFlight;

    public RedisFixedWindowRateLimiter(RedisRateLimitStore store, string policy, string partition, int permitLimit, TimeSpan window, TimeProvider time)
    {
        _store = store;
        _policy = policy;
        _partition = partition;
        _permitLimit = permitLimit;
        _window = window;
        _time = time;
        _lastUsed = time.GetTimestamp();
        _local = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 });
    }

    /// <summary>Null while a request is being counted, so the partitioned limiter never disposes this one mid-request.</summary>
    public override TimeSpan? IdleDuration =>
        Volatile.Read(ref _inFlight) > 0 ? null : _time.GetElapsedTime(Interlocked.Read(ref _lastUsed));

    public override RateLimiterStatistics? GetStatistics() => _local.GetStatistics();

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => permitCount == 0 ? Acquired : NotDecided;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        if (permitCount == 0)
        {
            return Acquired;
        }

        Interlocked.Increment(ref _inFlight);
        try
        {
            var counted = await _store.CountAsync(_policy, _partition, permitCount, _window);
            if (counted is not { } window)
            {
                // Redis unavailable: this pod's own window, as before the shared counters.
                return await _local.AcquireAsync(permitCount, cancellationToken);
            }

            return window.Count <= _permitLimit ? Acquired : new Lease(false, window.UntilReset);
        }
        finally
        {
            Interlocked.Exchange(ref _lastUsed, _time.GetTimestamp());
            Interlocked.Decrement(ref _inFlight);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _local.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override ValueTask DisposeAsyncCore() => _local.DisposeAsync();

    private sealed class Lease(bool isAcquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => isAcquired;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is { } value && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = value;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
