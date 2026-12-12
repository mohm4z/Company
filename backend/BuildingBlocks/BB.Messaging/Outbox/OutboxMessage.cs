namespace BB.Messaging.Outbox;

/// <summary>An integration event waiting in the service's database to be sent to Kafka (one row of OUTBOX_MESSAGES).</summary>
public sealed class OutboxMessage
{
    private OutboxMessage(
        Guid messageId, string topic, string messageKey, string eventType, string payload, DateTime occurredAtUtc, string? traceParent)
    {
        MessageId = messageId;
        Topic = topic;
        MessageKey = messageKey;
        EventType = eventType;
        Payload = payload;
        OccurredAtUtc = occurredAtUtc;
        TraceParent = MessageHeaders.IsValidTraceParent(traceParent) ? traceParent : null;
    }

    /// <summary>Database sequence: messages are sent in this order.</summary>
    public long Id { get; private set; }

    /// <summary>Unique message id, sent as the <c>message-id</c> header. Consumers use it to drop duplicates.</summary>
    public Guid MessageId { get; private set; }

    public string Topic { get; private set; }

    public string MessageKey { get; private set; }

    public string EventType { get; private set; }

    /// <summary>The event serialized as JSON.</summary>
    public string Payload { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>
    /// W3C <c>traceparent</c> of the code that enqueued the message (the request, consumer or job), sent as the
    /// <c>traceparent</c> header so consumers continue that trace (docs/plans/LOGGING-PLAN.md §7). Null outside a trace.
    /// </summary>
    public string? TraceParent { get; private set; }

    /// <summary>When the broker acknowledged the message; null while it waits.</summary>
    public DateTime? ProcessedAtUtc { get; private set; }

    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    public const string OversizeDisposition = "outbox.oversize";

    /// <param name="traceParent">
    /// The trace to continue, normally <see cref="MessageHeaders.CurrentTraceParent"/>; null (or an invalid value) for none.
    /// </param>
    public static OutboxMessage Create(
        string topic, string messageKey, string eventType, string payload, DateTime occurredAtUtc, string? traceParent) =>
        new(Guid.NewGuid(), topic, messageKey, eventType, payload, occurredAtUtc, traceParent);

    public void MarkPublished(DateTime nowUtc)
    {
        Attempts++;
        ProcessedAtUtc = nowUtc;
        LastError = null;
    }

    public void MarkFailed(string error)
    {
        Attempts++;
        LastError = error.Length > OutboxMessageConfiguration.LastErrorMaxLength
            ? error[..OutboxMessageConfiguration.LastErrorMaxLength]
            : error;
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private OutboxMessage()
    {
    }
#pragma warning restore CS8618
}
