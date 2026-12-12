using System.ComponentModel;
using System.Text.Json;
using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;

namespace Integration.Api.Requests;

/// <summary>New settings of a connection, validated against the connector's settings JSON Schema.</summary>
public sealed record UpdateConnectionSettingsRequest(
    [property: Description("The settings object; its shape is the connector's settingsSchema (GET /integration/connectors).")] JsonElement Settings,
    [property: Description("New display name; omit to keep it.")] string? Name,
    [property: Description("What the calls log keeps; omit to keep it.")] CallLogLevel? LogLevel);

/// <summary>The policy of one operation. Ranges are checked; see the field descriptions.</summary>
public sealed record ConnectionPolicyRequest(
    [property: Description("Vendor call timeout, 100-120000 ms.")] int TimeoutMs,
    [property: Description("Async: attempts before Failed, 1-20.")] int MaxAttempts,
    [property: Description("Async: first retry delay, 1000-3600000 ms; doubles per attempt.")] int RetryInitialDelayMs,
    [property: Description("Async: longest retry delay, 1000-86400000 ms, not below the first.")] int RetryMaxDelayMs,
    [property: Description("Circuit breaker opens at this failure percentage, 1-100.")] int BreakerFailureRatioPercent,
    [property: Description("…of at least this many calls in 30 s, 2-10000.")] int BreakerMinimumThroughput,
    [property: Description("…and stays open this long, 1-3600 s.")] int BreakerBreakSeconds,
    [property: Description("Concurrent vendor calls per pod, 1-10000.")] int ConcurrencyLimit,
    [property: Description("Vendor calls per second per pod, 0 (no limit)-100000.")] int RateLimitPerSecond,
    [property: Description("Async: keep the order per ordering key.")] bool Ordered)
{
    public PolicyValues ToValues() => new(
        TimeoutMs, MaxAttempts, RetryInitialDelayMs, RetryMaxDelayMs, BreakerFailureRatioPercent,
        BreakerMinimumThroughput, BreakerBreakSeconds, ConcurrencyLimit, RateLimitPerSecond, Ordered);
}

/// <summary>A secret value. Write-only: it is encrypted at once and never returned or logged.</summary>
public sealed record SetSecretRequest([property: Description("The secret value, at most 4000 characters.")] string? Value)
{
    public override string ToString() => "SetSecretRequest { Value = *** }";
}

/// <summary>Which connection serves the capability, and whether the binding is on.</summary>
public sealed record SetBindingRequest(
    [property: Description("A connection whose connector implements the capability.")] string? ConnectionId,
    [property: Description("False: calls get Disabled; async requests pause.")] bool Enabled);
