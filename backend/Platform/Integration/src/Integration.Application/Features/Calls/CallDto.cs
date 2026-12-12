using Integration.Domain.Calls.Enums;

namespace Integration.Application.Features.Calls;

/// <summary>One calls-log row without its bodies (docs/plans/INTEGRATION-PLAN.md §10 <c>INT_CALLS</c>, §11).</summary>
/// <param name="Attempt">Attempts made inside this call (a sync call retried once shows 2).</param>
/// <param name="RequestId">The idempotency key of a sync write, or the request id of an async attempt.</param>
/// <param name="Detail">Rejection code and message, or why the call failed; for operators.</param>
public sealed record CallDto(
    Guid CallId,
    CallDirection Direction,
    string Operation,
    string? ConnectionId,
    string? Caller,
    CallOutcome Outcome,
    int? VendorStatus,
    int DurationMs,
    int Attempt,
    string? RequestId,
    string? CorrelationId,
    string? ErrorId,
    string? TraceId,
    string? Detail,
    DateTime AtUtc);

/// <summary>One calls-log row with its masked bodies, which only <c>Integration.Payloads.View</c> may see.</summary>
/// <param name="PayloadsVisible">False when the caller may not see bodies: both are then null whatever was stored.</param>
/// <param name="RequestPayload">Masked request body (protobuf JSON, at most 16 KB), when the connection logs bodies.</param>
/// <param name="ResponsePayload">Masked response body.</param>
public sealed record CallDetailsDto(CallDto Call, bool PayloadsVisible, string? RequestPayload, string? ResponsePayload);
