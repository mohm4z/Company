using BB.Domain;
using Integration.Domain.InboundMessages.Enums;

namespace Integration.Domain.InboundMessages;

/// <summary>
/// A partner webhook as received by the Gateway (docs/plans/INTEGRATION-PLAN.md D14, §9 <c>INT_INBOUND_MESSAGES</c>): stored
/// before it is processed, the partner's event id unique per partner. Phase I2 creates the table; I5 fills it.
/// </summary>
public sealed class InboundMessage
{
    /// <summary>Largest accepted body, in bytes (the Gateway refuses bigger ones).</summary>
    public const int MaxBodyBytes = 256 * 1024;

    private InboundMessage(Guid id, string partnerId, string eventType, string eventId, string body, DateTime nowUtc)
    {
        Id = id;
        PartnerId = partnerId;
        EventType = eventType;
        EventId = eventId;
        Body = body;
        State = InboundMessageState.Received;
        ReceivedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>The receipt id returned to the partner.</summary>
    public Guid Id { get; private init; }

    public string PartnerId { get; private init; }

    public string EventType { get; private init; }

    public string EventId { get; private init; }

    public string Body { get; private init; }

    public InboundMessageState State { get; private set; }

    public int Attempts { get; private set; }

    public string? LastErrorId { get; private set; }

    public string? TraceId { get; private init; }

    public DateTime ReceivedAtUtc { get; private init; }

    public DateTime? ProcessedAtUtc { get; private set; }

    /// <summary>The capability whose internal event the message became (set when processed).</summary>
    public string? CapabilityId { get; private set; }

    /// <summary>Why the last processing failed (no personal data: the connector's message), or null.</summary>
    public string? LastDetail { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public const int DetailMaxLength = 1000;

    public static InboundMessage Receive(Guid id, string partnerId, string eventType, string eventId, string body, string? traceId, DateTime nowUtc) =>
        new(id, partnerId, eventType, eventId, body, nowUtc) { TraceId = traceId };

    /// <summary>The connector mapped it and its internal event is in the outbox (same save).</summary>
    public void Processed(string capabilityId, DateTime nowUtc)
    {
        Attempts++;
        State = InboundMessageState.Processed;
        CapabilityId = capabilityId;
        LastErrorId = null;
        LastDetail = null;
        ProcessedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Mapping failed: <c>Failed</c> until an operator replays it (docs/plans/INTEGRATION-PLAN.md §9 step 5).</summary>
    public void Fail(string errorId, string? detail, DateTime nowUtc)
    {
        Attempts++;
        State = InboundMessageState.Failed;
        LastErrorId = errorId;
        LastDetail = detail is { Length: > DetailMaxLength } ? detail[..DetailMaxLength] : detail;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>An operator's replay: a <c>Failed</c> message is processed again (same receipt). 409 in any other state.</summary>
    public Result Replay(DateTime nowUtc)
    {
        if (State != InboundMessageState.Failed)
        {
            return Result.Failure(InboundMessageErrors.WrongState(Id, State));
        }

        State = InboundMessageState.Received;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private InboundMessage()
    {
    }
#pragma warning restore CS8618
}
