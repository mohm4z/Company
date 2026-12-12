using System.Diagnostics;
using System.Globalization;
using BB.Observability;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;

namespace BB.Messaging;

/// <summary>
/// The activities that carry a request's trace across Kafka (docs/plans/LOGGING-PLAN.md §7). Created with
/// <c>new Activity(…)</c> and an explicit parent, so they need no OpenTelemetry listener; their only job (for now) is to
/// be <see cref="Activity.Current"/> while the publisher and the consumers work and log, so their lines (and the outbox
/// messages and audit records they cause) get the request's <c>trace.id</c>.
/// </summary>
public static class MessageTracing
{
    public const string PublishActivity = "BB.Messaging.Publish";
    public const string ConsumeActivity = "BB.Messaging.Consume";

    /// <summary>
    /// Starts handling one consumed message: an activity that continues the message's <c>traceparent</c> header (or a
    /// new trace when the header is missing or invalid: old messages, other producers; never a child of whatever was
    /// current before), and a logger scope with <c>labels.kafka_topic</c>, <c>kafka_partition</c>, <c>kafka_offset</c>,
    /// <c>message_id</c> and <c>event_type</c>. Dispose it when the message is done.
    /// </summary>
    public static ConsumedMessage BeginConsume<TValue>(ILogger logger, ConsumeResult<string, TValue> result, string topic)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(result);
        var headers = result.Message?.Headers;
        var operation = Start(ConsumeActivity, headers?.GetString(MessageHeaders.TraceParent), newTraceWithoutParent: true);
        var messageId = headers?.GetString(MessageHeaders.MessageId);
        var eventType = headers?.GetString(MessageHeaders.EventType);
        var scope = logger.BeginScope(KafkaFields(result.Topic ?? topic, result.Partition, result.Offset, messageId, eventType));
        return new ConsumedMessage(operation, scope, messageId, eventType);
    }

    /// <summary>
    /// A child of the trace stored with an outbox message (<paramref name="traceParent"/>); without one, a child of the
    /// current activity (the publisher round).
    /// </summary>
    internal static TracedOperation StartPublish(string? traceParent) => Start(PublishActivity, traceParent, newTraceWithoutParent: false);

    /// <summary>
    /// The scope of a consumed message. All strings, so they land in <c>labels</c> (numbers would go to <c>metadata</c>).
    /// </summary>
    internal static Dictionary<string, object> KafkaFields(string topic, Partition partition, Offset offset, string? messageId, string? eventType)
    {
        var fields = new Dictionary<string, object>
        {
            [LogFields.KafkaTopic] = topic,
            [LogFields.KafkaPartition] = partition.Value.ToString(CultureInfo.InvariantCulture),
            [LogFields.KafkaOffset] = offset.Value.ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrEmpty(messageId))
        {
            fields[LogFields.MessageId] = messageId;
        }

        if (!string.IsNullOrEmpty(eventType))
        {
            fields[LogFields.EventType] = eventType;
        }

        return fields;
    }

    private static TracedOperation Start(string name, string? traceParent, bool newTraceWithoutParent)
    {
        var previous = Activity.Current;
        var activity = new Activity(name);
        activity.SetIdFormat(ActivityIdFormat.W3C);
        if (MessageHeaders.IsValidTraceParent(traceParent) && ActivityContext.TryParse(traceParent, null, out var parent))
        {
            activity.SetParentId(parent.TraceId, parent.SpanId, parent.TraceFlags);
        }
        else if (newTraceWithoutParent)
        {
            // Start() would otherwise make the current activity the parent.
            Activity.Current = null;
        }

        return new TracedOperation(activity.Start(), previous);
    }
}

/// <summary>A started activity; disposing it stops the activity and makes the previous one current again.</summary>
internal sealed class TracedOperation(Activity activity, Activity? previous) : IDisposable
{
    public Activity Activity { get; } = activity;

    public void Dispose()
    {
        Activity.Stop();
        Activity.Current = previous;
    }
}

/// <summary>One consumed message being handled (<see cref="MessageTracing.BeginConsume{TValue}"/>): its activity and log scope.</summary>
public sealed class ConsumedMessage : IDisposable
{
    private readonly TracedOperation _operation;
    private readonly IDisposable? _scope;

    internal ConsumedMessage(TracedOperation operation, IDisposable? scope, string? messageId, string? eventType)
    {
        _operation = operation;
        _scope = scope;
        MessageId = messageId;
        EventType = eventType;
    }

    /// <summary>The message's activity (current while it is handled).</summary>
    public Activity Activity => _operation.Activity;

    /// <summary>The <c>message-id</c> header, if any.</summary>
    public string? MessageId { get; }

    /// <summary>The <c>event-type</c> header, if any.</summary>
    public string? EventType { get; }

    public void Dispose()
    {
        _scope?.Dispose();
        _operation.Dispose();
    }
}
