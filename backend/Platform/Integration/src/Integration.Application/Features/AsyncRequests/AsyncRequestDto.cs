using System.ComponentModel.DataAnnotations;
using Integration.Application.Features.Calls;
using Integration.Domain.AsyncRequests.Enums;

namespace Integration.Application.Features.AsyncRequests;

/// <summary>One async request (docs/plans/INTEGRATION-PLAN.md §8, §10 <c>INT_ASYNC_REQUESTS</c>, §11) without its bodies.</summary>
/// <param name="Attempts">Vendor attempts so far, replays included.</param>
/// <param name="NextAttemptAtUtc">When the worker tries it next (WaitingRetry), or checks the connection again (Paused).</param>
/// <param name="LastOutcome">The last attempt's outcome (Success, Unavailable, Timeout, Rejected, ...).</param>
/// <param name="LastErrorId">The last failure's error id (logs and calls log).</param>
/// <param name="RejectionCode">The vendor's reason when it refused the request.</param>
public sealed record AsyncRequestDto(
    Guid RequestId,
    string OperationId,
    string Caller,
    string? CorrelationId,
    string? OrderingKey,
    AsyncRequestState State,
    int Attempts,
    DateTime? NextAttemptAtUtc,
    string? ConnectionId,
    string? LastOutcome,
    string? LastErrorId,
    string? LastDetail,
    string? RejectionCode,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? CompletedAtUtc)
{
    /// <summary>What the caller may do with it: <c>replay</c>, <c>cancel</c>, <c>viewPayloads</c> (from their permissions and the state).</summary>
    [Required]
    public IReadOnlyList<string> Actions { get; init; } = [];
}

/// <summary>One async request with its attempts (the calls-log rows) and, for <c>Integration.Payloads.View</c>, its bodies.</summary>
/// <param name="Payload">The request message (protobuf JSON, masked), when the caller may see bodies.</param>
/// <param name="Result">The result message (protobuf JSON) of a succeeded request, when the caller may see bodies.</param>
public sealed record AsyncRequestDetailsDto(
    AsyncRequestDto Request, bool PayloadsVisible, string? Payload, string? Result, IReadOnlyList<CallDto> AttemptCalls);

/// <summary>Filters of <c>GET /integration/async-requests</c>; they combine with AND.</summary>
public sealed record AsyncRequestFilter(AsyncRequestState? State, string? OperationId, string? Caller, string? CorrelationId);
