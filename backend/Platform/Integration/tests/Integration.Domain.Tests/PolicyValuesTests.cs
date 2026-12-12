using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;

namespace Integration.Domain.Tests;

public sealed class PolicyValuesTests
{
    [Fact]
    public void The_code_defaults_are_valid() => Assert.True(PolicyValues.Default.Validate().IsSuccess);

    public static TheoryData<PolicyValues, string> OutOfRange() => new()
    {
        { PolicyValues.Default with { TimeoutMs = 99 }, "timeoutMs" },
        { PolicyValues.Default with { TimeoutMs = 120_001 }, "timeoutMs" },
        { PolicyValues.Default with { MaxAttempts = 0 }, "maxAttempts" },
        { PolicyValues.Default with { MaxAttempts = 21 }, "maxAttempts" },
        { PolicyValues.Default with { RetryInitialDelayMs = 999 }, "retryInitialDelayMs" },
        { PolicyValues.Default with { RetryInitialDelayMs = 60_000, RetryMaxDelayMs = 30_000 }, "retryMaxDelayMs" },
        { PolicyValues.Default with { BreakerFailureRatioPercent = 0 }, "breakerFailureRatioPercent" },
        { PolicyValues.Default with { BreakerFailureRatioPercent = 101 }, "breakerFailureRatioPercent" },
        { PolicyValues.Default with { BreakerMinimumThroughput = 1 }, "breakerMinimumThroughput" },
        { PolicyValues.Default with { BreakerBreakSeconds = 0 }, "breakerBreakSeconds" },
        { PolicyValues.Default with { ConcurrencyLimit = 0 }, "concurrencyLimit" },
        { PolicyValues.Default with { RateLimitPerSecond = -1 }, "rateLimitPerSecond" },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void Values_out_of_range_name_their_field(PolicyValues values, string field)
    {
        var result = values.Validate();

        Assert.True(result.IsFailure);
        Assert.Contains(result.Errors, e => e.Field == field);
    }

    [Fact]
    public void Rate_limit_zero_means_unlimited_and_is_valid() =>
        Assert.True((PolicyValues.Default with { RateLimitPerSecond = 0 }).Validate().IsSuccess);

    [Fact]
    public void A_call_caps_stored_payloads()
    {
        var call = Call.Record(Guid.NewGuid(), CallDirection.Test, "test", "mockpartner", "u", CallOutcome.Success, 12,
            DateTime.UtcNow, requestPayload: new string('x', 40_000));

        Assert.True(call.RequestPayload!.Length <= Call.MaxPayloadLength);
    }
}
