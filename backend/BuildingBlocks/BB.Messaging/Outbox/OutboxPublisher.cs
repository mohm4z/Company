using System.Text;
using BB.Observability;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Outbox;

/// <summary>
/// Background job: sends the pending OUTBOX_MESSAGES rows to Kafka, oldest first, and marks each one sent once
/// the broker acknowledged it. It runs right after a commit that added rows (<see cref="OutboxSignal"/>), and also
/// every <see cref="KafkaOptions.OutboxPollingInterval"/> to retry failures and pick up rows written by other processes. If Kafka is down the rows simply wait and go out when it is back (at-least-once:
/// a crash between "sent" and "marked" resends the message, which consumers drop by its message id).
/// <para>
/// Tracing (docs/plans/LOGGING-PLAN.md §7): each round is a <see cref="BackgroundRun"/> (<c>labels.job: outbox-publisher</c>,
/// its own trace; a failed round is logged once with an error id). Each message is sent inside an activity whose parent
/// is the trace stored with the row, so its "Published …" line has the request's <c>trace.id</c>, and the message
/// carries that trace on in its <c>traceparent</c> header.
/// </para>
/// </summary>
/// <remarks>
/// Every pod runs a publisher, but a round only sends while it holds the OUTBOX_LOCK row (<see cref="OutboxPublishLock"/>),
/// so at most one pod of a service sends at a time and the rows go out once, in <see cref="OutboxMessage.Id"/> order.
/// </remarks>
internal sealed class OutboxPublisher<TDbContext>(
    IServiceScopeFactory scopeFactory,
    KafkaProducer producer,
    OutboxSignal signal,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxPublisher<TDbContext>> logger) : BackgroundService
    where TDbContext : DbContext
{
    internal const string JobName = "outbox-publisher";

    /// <summary>Returned by a round that found the lock taken by another pod.</summary>
    internal const int LockBusy = -1;

    /// <summary>
    /// Wait after a round that found the lock taken: short, so rows committed on this pod while another one was sending
    /// go out soon after it lets go, instead of after the whole <see cref="KafkaOptions.OutboxPollingInterval"/>.
    /// </summary>
    internal static readonly TimeSpan LockBusyRetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>How often a pod counts the pending rows for <c>company.outbox.pending</c> (not on every round).</summary>
    internal static readonly TimeSpan BacklogMeasureInterval = TimeSpan.FromSeconds(15);

    private readonly KafkaOptions _options = options.Value;

    private DateTimeOffset _backlogMeasuredAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Outbox publisher started for {DbContext}", typeof(TDbContext).Name);

        while (!stoppingToken.IsCancellationRequested)
        {
            int sent;
            try
            {
                sent = await RunRoundAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            // A full batch probably means more are waiting: go again at once.
            if (sent < _options.OutboxBatchSize)
            {
                try
                {
                    var wait = sent == LockBusy && LockBusyRetryDelay < _options.OutboxPollingInterval ? LockBusyRetryDelay : _options.OutboxPollingInterval;
                    await signal.WaitAsync(wait, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>One round in its own <see cref="BackgroundRun"/>; a failure is logged there (once, with an error id).</summary>
    internal async Task<int> RunRoundAsync(CancellationToken cancellationToken)
    {
        using var run = BackgroundRun.Start(logger, JobName);
        try
        {
            return await PublishBatchAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            run.Fail(ex, "the next round retries");
            return 0;
        }
    }

    private async Task<int> PublishBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await MeasureBacklogAsync(db, cancellationToken);

        // One pod at a time (round-2 A-01): the round runs in a transaction that holds the OUTBOX_LOCK row, so two pods
        // never send the same rows or interleave one key's messages. A pod that finds the row taken skips the round.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await OutboxPublishLock.TryAcquireAsync(db, transaction, Environment.MachineName, timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
        {
            logger.LogDebug("Outbox of {DbContext} is being sent by another instance; skipping this round", typeof(TDbContext).Name);
            return LockBusy;
        }

        var rows = db.Set<OutboxMessage>();
        var eligible = rows.Where(m => m.ProcessedAtUtc == null);
        if (_options.OutboxMaxEnvelopeBytes.HasValue)
        {
            eligible = eligible.Where(m => !rows.Any(parked => parked.ProcessedAtUtc == null
                && parked.LastError == OutboxMessage.OversizeDisposition && parked.Topic == m.Topic
                && parked.MessageKey == m.MessageKey && parked.Id <= m.Id));
        }

        var pending = await eligible.OrderBy(m => m.Id)
            .Take(_options.OutboxBatchSize)
            .ToListAsync(cancellationToken);

        var sent = 0;
        var blocked = new HashSet<(string Topic, string Key)>();
        foreach (var message in pending)
        {
            var stream = (message.Topic, message.MessageKey);
            if (blocked.Contains(stream))
            {
                continue;
            }

            if (!await PublishAsync(message, cancellationToken))
            {
                if (message.LastError == OutboxMessage.OversizeDisposition)
                {
                    blocked.Add(stream);
                    continue;
                }

                // A transport failure may affect the whole broker. Retry the batch on the next poll.
                break;
            }

            sent++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return sent;
    }

    /// <summary>
    /// Every pod measures, lock or not, so the gauge stays current when the sending pod is the stuck one (round-3 A-08).
    /// </summary>
    private async Task MeasureBacklogAsync(TDbContext db, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (now - _backlogMeasuredAt < BacklogMeasureInterval)
        {
            return;
        }

        _backlogMeasuredAt = now;
        var pending = db.Set<OutboxMessage>().Where(m => m.ProcessedAtUtc == null);
        var count = await pending.LongCountAsync(cancellationToken);
        var oldest = count == 0 ? null : await pending.MinAsync(m => (DateTime?)m.OccurredAtUtc, cancellationToken);
        MessagingMetrics.RecordOutbox(typeof(TDbContext).Name, count, oldest);
    }

    private async Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        // The request's trace, continued: this activity is the parent of the consumers' activities.
        using var operation = MessageTracing.StartPublish(message.TraceParent);
        try
        {
            var record = ToKafkaMessage(message, operation.Activity.Id);
            if (_options.OutboxMaxEnvelopeBytes is { } maximum)
            {
                var encoded = (long)Encoding.UTF8.GetByteCount(record.Key) + Encoding.UTF8.GetByteCount(record.Value)
                    + record.Headers.Sum(header => (long)Encoding.UTF8.GetByteCount(header.Key) + header.GetValueBytes().Length);
                if (encoded > maximum)
                {
                    Park(message);
                    return false;
                }
            }

            var result = await producer.Producer.ProduceAsync(message.Topic, record, cancellationToken);
            message.MarkPublished(timeProvider.GetUtcNow().UtcDateTime);
            logger.LogInformation(
                "Published {EventType} {MessageId} to {Topic} [partition {Partition} @ offset {Offset}] key {Key}",
                message.EventType, message.MessageId, result.Topic, result.Partition.Value, result.Offset.Value, message.MessageKey);
            return true;
        }
        catch (ProduceException<string, string> ex)
        {
            // Not an error: Kafka unreachable is retried by the next round, and the row keeps the reason.
            if (_options.OutboxMaxEnvelopeBytes.HasValue && ex.Error.Code == ErrorCode.MsgSizeTooLarge)
            {
                Park(message);
                return false;
            }

            message.MarkFailed(ex.Error.Reason);
            logger.LogWarning("Could not publish {EventType} {MessageId} (attempt {Attempt}): {Reason}",
                message.EventType, message.MessageId, message.Attempts, ex.Error.Reason);
            return false;
        }
    }

    private void Park(OutboxMessage message)
    {
        message.MarkFailed(OutboxMessage.OversizeDisposition);
        logger.LogError("Outbox record {MessageId} on {Topic} exceeds the record size limit and needs redrive", message.MessageId, message.Topic);
    }

    /// <param name="publishTraceParent">
    /// The publishing activity's id: sent as <c>traceparent</c> when the row has a trace (same trace id, the publish
    /// as parent span). A row without a trace (written before L3, or outside any trace) is sent without the header.
    /// </param>
    internal static Message<string, string> ToKafkaMessage(OutboxMessage message, string? publishTraceParent)
    {
        var headers = new Headers
        {
            { MessageHeaders.MessageId, Encoding.UTF8.GetBytes(message.MessageId.ToString()) },
            { MessageHeaders.EventType, Encoding.UTF8.GetBytes(message.EventType) },
        };
        if (message.TraceParent is not null)
        {
            headers.AddTraceParent(publishTraceParent ?? message.TraceParent);
        }

        return new Message<string, string> { Key = message.MessageKey, Value = message.Payload, Headers = headers };
    }
}
