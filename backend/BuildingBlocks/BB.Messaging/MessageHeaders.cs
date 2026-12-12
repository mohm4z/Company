using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;

namespace BB.Messaging;

/// <summary>
/// Kafka message layout shared by every service: key = partition key, value = the event as JSON,
/// headers = <see cref="MessageId"/> (for de-duplication), <see cref="EventType"/> (for dispatch) and, when the message
/// was produced inside a trace, <see cref="TraceParent"/> (W3C trace context, docs/plans/LOGGING-PLAN.md §7).
/// </summary>
public static class MessageHeaders
{
    public const string MessageId = "message-id";
    public const string EventType = "event-type";

    /// <summary>W3C <c>traceparent</c> (<c>00-&lt;trace id&gt;-&lt;span id&gt;-&lt;flags&gt;</c>): consumers continue this trace.</summary>
    public const string TraceParent = "traceparent";

    /// <summary>Dead-letter headers (round-2 A-03): who gave up on the message, why, and where it came from.</summary>
    public const string DeadLetterConsumerGroup = "dlq-consumer-group";
    public const string DeadLetterError = "dlq-error";
    public const string DeadLetterAttempts = "dlq-attempts";
    public const string DeadLetterSource = "dlq-source";
    public const string DeadLetterAtUtc = "dlq-at-utc";

    /// <summary>
    /// Error headers of a dead-lettered copy (docs/plans/ERROR-HANDLING-PLAN.md §7): the error code
    /// (<c>SYS-PLT-0001</c> for an exception, the handler's code for a refusal), the error id of the log line that tells
    /// why, and <see cref="ErrorKinds"/>. Dots, as the plan names them: Kafka header names are free text.
    /// </summary>
    public const string ErrorCode = "error.code";
    public const string ErrorId = "error.id";
    public const string ErrorKind = "error.kind";

    /// <summary>The values of <see cref="ErrorKind"/>.</summary>
    public static class ErrorKinds
    {
        /// <summary>It failed after its retries (an exception, a dependency away): replaying it may work once the cause is fixed.</summary>
        public const string Transient = "transient";

        /// <summary>The handler refused it on a business rule, at once and without retries: replaying it gives the same answer.</summary>
        public const string Permanent = "permanent";
    }

    /// <summary>Length of a W3C <c>traceparent</c> of version 00 (the size of the outbox's TRACE_PARENT column).</summary>
    public const int TraceParentLength = 55;

    /// <summary>JSON settings of event payloads (camelCase, as in the HTTP APIs).</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string? GetString(this Headers headers, string name) =>
        headers.TryGetLastBytes(name, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;

    /// <summary>
    /// Adds <see cref="TraceParent"/> = <paramref name="traceParent"/> when it is a valid W3C value; nothing otherwise.
    /// </summary>
    public static Headers AddTraceParent(this Headers headers, string? traceParent)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (IsValidTraceParent(traceParent))
        {
            headers.Remove(TraceParent);
            headers.Add(TraceParent, Encoding.UTF8.GetBytes(traceParent!));
        }

        return headers;
    }

    /// <summary>Adds the <see cref="TraceParent"/> of <see cref="Activity.Current"/>; nothing outside a (W3C) trace.</summary>
    public static Headers AddTraceParent(this Headers headers) => headers.AddTraceParent(CurrentTraceParent());

    /// <summary>The W3C <c>traceparent</c> of <see cref="Activity.Current"/>, or null outside a (W3C) trace.</summary>
    public static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;

    /// <summary>True for a W3C <c>traceparent</c> this code can continue (non-zero trace and span ids).</summary>
    public static bool IsValidTraceParent(string? traceParent) =>
        traceParent is { Length: TraceParentLength } && ActivityContext.TryParse(traceParent, null, out _);
}
