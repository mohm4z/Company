namespace Platform.Integration.Client;

/// <summary>A vendor's business refusal: <see cref="Code"/> is stable (e.g. <c>tax-number.invalid</c>), the message is the vendor's.</summary>
public sealed record IntegrationRejection(string Code, string Message);

/// <summary>
/// The result of a sync capability call (docs/plans/INTEGRATION-PLAN.md D7, §7): one type for the answers Integration decided
/// (<c>CallInfo</c>) and for transport failures (gRPC status), so a caller never catches <c>RpcException</c>. A caller
/// continues only when <see cref="IsSuccess"/>; on any failure <see cref="ErrorId"/> is set (from Integration, or made
/// and logged here when Integration could not be reached), so the user's message and the operator's logs meet.
/// </summary>
public sealed record IntegrationResult<T>
    where T : class
{
    public required IntegrationOutcome Outcome { get; init; }

    /// <summary>The capability's answer; set only on <see cref="IntegrationOutcome.Success"/>.</summary>
    public T? Value { get; init; }

    /// <summary>Set only on <see cref="IntegrationOutcome.Rejected"/>.</summary>
    public IntegrationRejection? Rejection { get; init; }

    /// <summary>The calls-log row in Integration (null when the call never reached Integration).</summary>
    public string? CallId { get; init; }

    /// <summary>Set on every outcome but <see cref="IntegrationOutcome.Success"/>.</summary>
    public string? ErrorId { get; init; }

    /// <summary>A <see cref="IntegrationOutcome.Timeout"/> of a non-idempotent operation: the vendor may have applied it.</summary>
    public bool OutcomeUnknown { get; init; }

    /// <summary>For logs: the gRPC status of a transport failure. Never shown to users.</summary>
    public string? Detail { get; init; }

    public bool IsSuccess => Outcome == IntegrationOutcome.Success && Value is not null;
}
