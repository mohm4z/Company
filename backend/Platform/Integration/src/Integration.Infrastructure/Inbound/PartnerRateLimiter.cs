using System.Collections.Concurrent;
using System.Threading.RateLimiting;

namespace Integration.Infrastructure.Inbound;

/// <summary>
/// The per-partner request limit of this Gateway pod (docs/plans/INTEGRATION-PLAN.md §15 "Rate limits": per partner, per pod):
/// a fixed one-minute window of the partner's <c>RateLimitPerMinute</c>, no queue. A changed limit takes effect with the
/// next request (a new window).
/// </summary>
internal sealed class PartnerRateLimiter : IDisposable
{
    private readonly ConcurrentDictionary<string, (int Limit, FixedWindowRateLimiter Limiter)> _limiters = new(StringComparer.Ordinal);

    /// <returns>Null when the request may go on; else how long the partner should wait.</returns>
    public TimeSpan? TryAcquire(string partnerId, int perMinute)
    {
        var entry = _limiters.AddOrUpdate(
            partnerId,
            _ => (perMinute, Create(perMinute)),
            (_, current) =>
            {
                if (current.Limit == perMinute)
                {
                    return current;
                }

                current.Limiter.Dispose();
                return (perMinute, Create(perMinute));
            });
        using var lease = entry.Limiter.AttemptAcquire();
        if (lease.IsAcquired)
        {
            return null;
        }

        return lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : TimeSpan.FromMinutes(1);
    }

    public void Dispose()
    {
        foreach (var (_, limiter) in _limiters.Values)
        {
            limiter.Dispose();
        }
    }

    private static FixedWindowRateLimiter Create(int perMinute) => new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = Math.Max(1, perMinute),
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true,
    });
}
