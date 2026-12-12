using BB.Domain;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;

namespace Integration.Application.Features.Invoke;

/// <summary>
/// What the invoke pipeline decided (docs/plans/INTEGRATION-PLAN.md D7, §7). Every outcome but <see cref="CallOutcome.Forbidden"/>
/// travels to the caller in <c>CallInfo</c> with status OK; Forbidden becomes <c>PERMISSION_DENIED</c>. A failed outcome's
/// <see cref="Error"/> (its <c>ITG</c> code) goes with it.
/// </summary>
public sealed record SyncResult<TResult>
    where TResult : class
{
    public required CallOutcome Outcome { get; init; }

    /// <summary>Set only when <see cref="Outcome"/> is Success.</summary>
    public TResult? Value { get; init; }

    public required Guid CallId { get; init; }

    /// <summary>Set on every failure; the same id is in Integration's log line of the call.</summary>
    public string? ErrorId { get; init; }

    public string? RejectionCode { get; init; }

    public string? RejectionMessage { get; init; }

    /// <summary>Timeout of a non-idempotent operation: the vendor may have applied it.</summary>
    public bool OutcomeUnknown { get; init; }

    /// <summary>Why, for operators (logs, calls log); never sent to the caller.</summary>
    public string? Detail { get; init; }

    /// <summary>The reply came from the idempotency store (a repeated key): no vendor call was made.</summary>
    public bool Replayed { get; init; }

    /// <summary>
    /// The error of a failed outcome (docs/plans/ERROR-HANDLING-PLAN.md §8, <see cref="CallOutcomeErrors.Of"/>): its
    /// <c>ITG</c> code, the vendor's code only as <c>vendorCode</c>, and <see cref="ErrorId"/>; null on success. It travels
    /// to the caller in <c>CallInfo.error_status</c> (and the <c>ErrorInfo</c> of a <c>PERMISSION_DENIED</c>).
    /// </summary>
    public Error? Error => Outcome == CallOutcome.Success ? null : CallOutcomeErrors.Of(Outcome, RejectionCode, ErrorId);
}
