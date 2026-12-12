using Integration.Domain.Calls.Enums;

namespace Integration.Domain.Calls;

/// <summary>
/// One logged execution (docs/plans/INTEGRATION-PLAN.md D19, §10 <c>INT_CALLS</c>): a sync call, an async attempt, an inbound
/// message or query, or a connection test. Payloads are masked and capped by the writer; retention 30 days. Written
/// once, never changed.
/// </summary>
public sealed class Call
{
    /// <summary>Largest stored request or response body, in characters.</summary>
    public const int MaxPayloadLength = 16 * 1024;

    private Call(Guid id, CallDirection direction, string operation, DateTime atUtc)
    {
        Id = id;
        Direction = direction;
        Operation = operation;
        AtUtc = atUtc;
    }

    public Guid Id { get; private init; }

    public CallDirection Direction { get; private init; }

    /// <summary>Operation id, inbound event type, query name, or <c>test</c>.</summary>
    public string Operation { get; private init; }

    public string? ConnectionId { get; private init; }

    /// <summary>Calling machine client (sync, async) or partner id (inbound).</summary>
    public string? Caller { get; private init; }

    public CallOutcome Outcome { get; private init; }

    public int? VendorStatus { get; private init; }

    public int DurationMs { get; private init; }

    public int Attempt { get; private init; }

    public string? RequestId { get; private init; }

    public string? CorrelationId { get; private init; }

    public string? ErrorId { get; private init; }

    public string? TraceId { get; private init; }

    /// <summary>Rejection code or failure reason, for operators.</summary>
    public string? Detail { get; private init; }

    public string? RequestPayload { get; private init; }

    public string? ResponsePayload { get; private init; }

    public DateTime AtUtc { get; private init; }

    public static Call Record(
        Guid id,
        CallDirection direction,
        string operation,
        string? connectionId,
        string? caller,
        CallOutcome outcome,
        int durationMs,
        DateTime atUtc,
        int attempt = 1,
        int? vendorStatus = null,
        string? requestId = null,
        string? correlationId = null,
        string? errorId = null,
        string? traceId = null,
        string? detail = null,
        string? requestPayload = null,
        string? responsePayload = null) =>
        new(id, direction, operation, atUtc)
        {
            ConnectionId = connectionId,
            Caller = caller,
            Outcome = outcome,
            DurationMs = durationMs,
            Attempt = attempt,
            VendorStatus = vendorStatus,
            RequestId = requestId,
            CorrelationId = correlationId,
            ErrorId = errorId,
            TraceId = traceId,
            Detail = Cap(detail, 1000),
            RequestPayload = Cap(requestPayload, MaxPayloadLength),
            ResponsePayload = Cap(responsePayload, MaxPayloadLength),
        };

    private static string? Cap(string? value, int max) => value is { Length: > 0 } && value.Length > max ? value[..max] : value;

#pragma warning disable CS8618 // Used by EF Core only.
    private Call()
    {
    }
#pragma warning restore CS8618
}
