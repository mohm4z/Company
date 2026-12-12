using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace BB.Messaging;

/// <summary>
/// The messaging instruments (round-3 A-08, docs/reference/METRICS.md), on the <c>Company.Messaging</c> meter that BB.Observability
/// exports:
/// <list type="bullet">
/// <item><c>company.outbox.pending</c> / <c>company.outbox.oldest_pending_age</c>: rows not sent to Kafka yet, per outbox
/// (DbContext), measured by every pod's publisher (read with <c>max by (service)</c>);</item>
/// <item><c>company.kafka.consumer.lag</c>: messages not handled yet per consumer group, topic and partition, measured
/// from the committed offsets by <see cref="KafkaConsumerLagMonitor"/>, so it keeps growing when a consumer is stuck.</item>
/// </list>
/// </summary>
public static class MessagingMetrics
{
    public const string MeterName = "Company.Messaging";

    private static readonly Meter Meter = new(MeterName);
    private static readonly ConcurrentDictionary<string, (long Pending, DateTime? OldestUtc)> Outboxes = new();
    private static readonly ConcurrentDictionary<(string Group, string Topic, int Partition), long> Lags = new();

    static MessagingMetrics()
    {
        Meter.CreateObservableGauge(
            "company.outbox.pending",
            () => Outboxes.Select(o => new Measurement<long>(o.Value.Pending, new KeyValuePair<string, object?>("outbox", o.Key))),
            unit: "{message}",
            description: "Outbox rows not sent to Kafka yet.");
        Meter.CreateObservableGauge(
            "company.outbox.oldest_pending_age",
            () => Outboxes.Select(o => new Measurement<double>(
                o.Value.OldestUtc is { } oldest ? Math.Max(0, (DateTime.UtcNow - oldest).TotalSeconds) : 0,
                new KeyValuePair<string, object?>("outbox", o.Key))),
            unit: "s",
            description: "Age of the oldest outbox row not sent yet (0 when none).");
        Meter.CreateObservableGauge(
            "company.kafka.consumer.lag",
            () => Lags.Select(l => new Measurement<long>(
                l.Value,
                new KeyValuePair<string, object?>("consumer_group", l.Key.Group),
                new KeyValuePair<string, object?>("topic", l.Key.Topic),
                new KeyValuePair<string, object?>("partition", l.Key.Partition))),
            unit: "{message}",
            description: "Messages in the partition after the consumer group's committed offset.");
    }

    internal static void RecordOutbox(string outbox, long pending, DateTime? oldestPendingUtc) =>
        Outboxes[outbox] = (pending, pending > 0 ? oldestPendingUtc : null);

    internal static void RecordLag(string group, string topic, int partition, long lag) =>
        Lags[(group, topic, partition)] = Math.Max(0, lag);
}
