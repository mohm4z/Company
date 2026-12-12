namespace Integration.Domain.Connections;

/// <summary>
/// The policy of one operation of a connection (<c>INT_CONNECTION_POLICIES</c>). Part of the Connection aggregate; one
/// column per value, so the audit log shows exactly which value changed.
/// </summary>
public sealed class ConnectionPolicy
{
    internal ConnectionPolicy(string connectionId, string operationId, PolicyValues values)
    {
        ConnectionId = connectionId;
        OperationId = operationId;
        Apply(values);
    }

    public string ConnectionId { get; private init; }

    public string OperationId { get; private init; }

    public int TimeoutMs { get; private set; }

    public int MaxAttempts { get; private set; }

    public int RetryInitialDelayMs { get; private set; }

    public int RetryMaxDelayMs { get; private set; }

    public int BreakerFailureRatioPercent { get; private set; }

    public int BreakerMinimumThroughput { get; private set; }

    public int BreakerBreakSeconds { get; private set; }

    public int ConcurrencyLimit { get; private set; }

    public int RateLimitPerSecond { get; private set; }

    public bool Ordered { get; private set; }

    public PolicyValues Values => new(
        TimeoutMs, MaxAttempts, RetryInitialDelayMs, RetryMaxDelayMs, BreakerFailureRatioPercent,
        BreakerMinimumThroughput, BreakerBreakSeconds, ConcurrencyLimit, RateLimitPerSecond, Ordered);

    internal void Apply(PolicyValues values)
    {
        TimeoutMs = values.TimeoutMs;
        MaxAttempts = values.MaxAttempts;
        RetryInitialDelayMs = values.RetryInitialDelayMs;
        RetryMaxDelayMs = values.RetryMaxDelayMs;
        BreakerFailureRatioPercent = values.BreakerFailureRatioPercent;
        BreakerMinimumThroughput = values.BreakerMinimumThroughput;
        BreakerBreakSeconds = values.BreakerBreakSeconds;
        ConcurrencyLimit = values.ConcurrencyLimit;
        RateLimitPerSecond = values.RateLimitPerSecond;
        Ordered = values.Ordered;
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private ConnectionPolicy()
    {
    }
#pragma warning restore CS8618
}
