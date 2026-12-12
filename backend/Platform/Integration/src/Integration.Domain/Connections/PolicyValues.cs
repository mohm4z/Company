using BB.Domain;

namespace Integration.Domain.Connections;

/// <summary>
/// The resilience and limit settings of one operation on one connection (docs/plans/INTEGRATION-PLAN.md §10
/// <c>INT_CONNECTION_POLICIES</c>, §7 sync pipeline, §8 async back-off). Validated against the ranges below on every change.
/// </summary>
public sealed record PolicyValues(
    int TimeoutMs,
    int MaxAttempts,
    int RetryInitialDelayMs,
    int RetryMaxDelayMs,
    int BreakerFailureRatioPercent,
    int BreakerMinimumThroughput,
    int BreakerBreakSeconds,
    int ConcurrencyLimit,
    int RateLimitPerSecond,
    bool Ordered)
{
    /// <summary>Code defaults (§7, §8): 10 s timeout; async 8 attempts from 30 s doubling up to 1 h; breaker 50 % of ≥ 20 calls, 15 s break.</summary>
    public static PolicyValues Default { get; } = new(
        TimeoutMs: 10_000,
        MaxAttempts: 8,
        RetryInitialDelayMs: 30_000,
        RetryMaxDelayMs: 3_600_000,
        BreakerFailureRatioPercent: 50,
        BreakerMinimumThroughput: 20,
        BreakerBreakSeconds: 15,
        ConcurrencyLimit: 50,
        RateLimitPerSecond: 0,
        Ordered: true);

    public Result Validate()
    {
        var errors = new List<Error>();
        Range(errors, TimeoutMs, 100, 120_000, "timeoutMs");
        Range(errors, MaxAttempts, 1, 20, "maxAttempts");
        Range(errors, RetryInitialDelayMs, 1_000, 3_600_000, "retryInitialDelayMs");
        Range(errors, RetryMaxDelayMs, 1_000, 86_400_000, "retryMaxDelayMs");
        if (RetryMaxDelayMs < RetryInitialDelayMs)
        {
            errors.Add(Error.Validation("Policy.RetryMaxDelayMs.TooSmall", "Must not be smaller than retryInitialDelayMs.", "retryMaxDelayMs"));
        }

        Range(errors, BreakerFailureRatioPercent, 1, 100, "breakerFailureRatioPercent");
        Range(errors, BreakerMinimumThroughput, 2, 10_000, "breakerMinimumThroughput");
        Range(errors, BreakerBreakSeconds, 1, 3_600, "breakerBreakSeconds");
        Range(errors, ConcurrencyLimit, 1, 10_000, "concurrencyLimit");
        Range(errors, RateLimitPerSecond, 0, 100_000, "rateLimitPerSecond");
        return errors.Count == 0 ? Result.Success() : Result.Failure([.. errors]);
    }

    private static void Range(List<Error> errors, int value, int min, int max, string field)
    {
        if (value < min || value > max)
        {
            errors.Add(Error.Validation("Policy.OutOfRange", $"Must be between {min} and {max}.", field));
        }
    }
}
