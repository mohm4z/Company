using System.Diagnostics;
using System.Text.Json;
using BB.Domain;
using BB.Domain.Errors;
using BB.Observability;
using BB.Observability.Errors;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Inbox;

/// <summary>
/// Base class of a Kafka consumer that handles each message exactly once in its effects:
/// <list type="number">
/// <item>message id already in INBOX_MESSAGES → skip (a redelivery);</item>
/// <item>otherwise the derived class handles it, and its changes + the inbox row are saved in ONE transaction;</item>
/// <item>only then is the offset stored (committed to Kafka in the background).</item>
/// </list>
/// A failing handler is retried (the consumer seeks back to the same offset) after <see cref="KafkaOptions.ConsumerRetryDelay"/>.
/// After <see cref="KafkaOptions.ConsumerMaxAttempts"/> failed attempts, and only while the service's database answers,
/// the message is copied to <c>{topic}{DeadLetterTopicSuffix}</c> with the dlq-* headers and the partition goes on
/// (round-2 A-03): one bad message no longer stops every later message of its partition.
/// <para>
/// Errors (docs/plans/ERROR-HANDLING-PLAN.md §7, Constitution 5.7): every dead-lettered copy carries
/// <see cref="MessageHeaders.ErrorCode"/>, <see cref="MessageHeaders.ErrorId"/> (the id of the log line that tells why)
/// and <see cref="MessageHeaders.ErrorKind"/>: <c>transient</c> for an exception (<c>SYS-PLT-0001</c>, after the retries)
/// or a refusal with a transient error, <c>permanent</c> for a handler's business refusal (a failed <see cref="Result"/>,
/// see <see cref="InboxHandling"/>), which is logged with its code and dead-lettered at once, without retries. No header
/// ever carries an exception's message.
/// </para>
/// <para>
/// Tracing (docs/plans/LOGGING-PLAN.md §7): each message is handled inside an activity that continues the producer's trace
/// (<c>traceparent</c> header), so the handler's logs, the outbox messages it enqueues and the audit records it causes
/// share the original request's trace id; and inside a scope with the Kafka fields. Each failed attempt is logged once,
/// at <c>Error</c>, with its own error id.
/// </para>
/// </summary>
/// <typeparam name="TDbContext">The service's DbContext; it must apply <see cref="InboxMessageConfiguration"/>.</typeparam>
public abstract class KafkaInboxConsumer<TDbContext>(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger logger) : BackgroundService
    where TDbContext : DbContext
{
    private readonly KafkaOptions _options = options.Value;

    /// <summary>The last failed attempt, for the dead-letter headers.</summary>
    private InboxFailure? _lastFailure;

    /// <summary>Topic that receives the messages this consumer gave up on.</summary>
    protected string DeadLetterTopic => Topic + _options.DeadLetterTopicSuffix;

    /// <summary>Topic to subscribe to.</summary>
    protected abstract string Topic { get; }

    /// <summary>
    /// Applies one event. Use services from <paramref name="services"/> (the message's scope) and do NOT call
    /// SaveChanges: the base class saves once, together with the inbox row.
    /// </summary>
    /// <returns>
    /// What happened (<see cref="InboxHandling"/>): <c>true</c> handled, <c>false</c> an event type unknown to this
    /// consumer (logged and skipped), or the failed <see cref="Result"/> of a refusal (nothing saved; a permanent one goes
    /// to <c>.dlq</c> at once).
    /// </returns>
    protected abstract Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// Runs after the handled event and its inbox row were committed (not for duplicates, unknown or unreadable events),
    /// in the same scope as <see cref="HandleAsync"/>: the place for work that must follow the commit, such as cache
    /// invalidation (docs/plans/CACHING-REALTIME-PLAN.md §5 rule 2). An exception here retries the message, which is then
    /// skipped as a duplicate, so keep it to work that does not throw.
    /// </summary>
    protected virtual Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken cancellationToken) => Task.CompletedTask;

    // Consume() blocks, so the loop gets its own thread instead of holding up the host's start.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => ConsumeLoopAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task ConsumeLoopAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ConsumerGroupId))
        {
            throw new InvalidOperationException($"'{KafkaOptions.SectionName}:{nameof(KafkaOptions.ConsumerGroupId)}' is required to consume {Topic}.");
        }

        var config = new ConsumerConfig
        {
            GroupId = _options.ConsumerGroupId,
            // A new consumer group starts from the oldest message still in the topic, so nothing is missed.
            AutoOffsetReset = AutoOffsetReset.Earliest,
            // Offsets are stored by hand after a message is handled, and committed in the background.
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false,
        }.WithPlatformSettings(_options);

        using var consumer = new ConsumerBuilder<string, string>(config)
            .SetErrorHandler((_, error) => logger.LogWarning("Kafka consumer ({Topic}): {Reason}", Topic, error.Reason))
            .SetPartitionsAssignedHandler((_, partitions) =>
                logger.LogInformation("Consumer group {Group} got {Topic} partitions [{Partitions}]",
                    _options.ConsumerGroupId, Topic, string.Join(", ", partitions.Select(p => p.Partition.Value))))
            .Build();

        consumer.Subscribe(Topic);
        logger.LogInformation("Consuming {Topic} as group {Group}", Topic, _options.ConsumerGroupId);

        TopicPartitionOffset? lastFailed = null;
        var attempt = 0;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<string, string>? result;
                try
                {
                    result = consumer.Consume(stoppingToken);
                }
                catch (ConsumeException ex)
                {
                    logger.LogWarning("Kafka consume error on {Topic}: {Reason}", Topic, ex.Error.Reason);
                    continue;
                }

                if (result?.Message is null)
                {
                    continue;
                }

                // The same message again after a failure: the next attempt.
                attempt = Equals(result.TopicPartitionOffset, lastFailed) ? attempt + 1 : 1;
                if (await HandleMessageAsync(result, attempt, stoppingToken)
                    || await TryDeadLetterAsync(result, attempt, stoppingToken))
                {
                    consumer.StoreOffset(result);
                    lastFailed = null;
                }
                else
                {
                    // Read the same message again next time: nothing after it on this partition is handled first.
                    lastFailed = result.TopicPartitionOffset;
                    consumer.Seek(result.TopicPartitionOffset);
                    await Task.Delay(_options.ConsumerRetryDelay, timeProvider, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host is stopping.
        }
        finally
        {
            consumer.Close();
        }
    }

    /// <summary>
    /// One delivery of one message, inside its own activity (a child of the message's <c>traceparent</c>, or a new
    /// trace) and a logger scope with the Kafka fields (docs/plans/LOGGING-PLAN.md §7). A failure is logged here, once per
    /// attempt, with its error id and code: an exception at <c>Error</c>; a handler's refusal at <c>Warning</c> (a
    /// permanent one is dead-lettered here at once).
    /// </summary>
    /// <returns>True when the message is done (handled, a duplicate or skipped); false when it must be retried.</returns>
    internal async Task<bool> HandleMessageAsync(ConsumeResult<string, string> result, int attempt, CancellationToken cancellationToken)
    {
        using var message = MessageTracing.BeginConsume(logger, result, Topic);
        var eventType = message.EventType;
        var messageId = message.MessageId;
        try
        {
            await ProcessAsync(result, eventType, messageId, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InboxRefusalException refusal) when (IsPermanent(refusal.Refusal))
        {
            // A business refusal: retrying gives the same answer. Logged with its code, then dead-lettered at once.
            message.Activity.SetStatus(ActivityStatusCode.Error);
            var failure = InboxFailure.Refused(refusal.Refusal, permanent: true);
            using (BeginErrorScope(failure))
            {
                logger.LogWarning("{EventType} {MessageId} from {Topic} [partition {Partition} @ offset {Offset}] was refused ({ErrorCode}: {ErrorMessage}); a retry would give the same answer",
                    eventType, messageId, Topic, result.Partition.Value, result.Offset.Value, failure.Code, failure.Description);
            }

            _lastFailure = failure;
            // Dead-lettering switched off (ConsumerMaxAttempts 0 = retry for ever): retried like any failure.
            return _options.ConsumerMaxAttempts > 0 && await DeadLetterAsync(result, attempt, failure, cancellationToken);
        }
        catch (InboxRefusalException refusal)
        {
            // A transient refusal (a dependency did not answer): retried like an exception, with the handler's code.
            message.Activity.SetStatus(ActivityStatusCode.Error);
            _lastFailure = InboxFailure.Refused(refusal.Refusal, permanent: false);
            using (BeginErrorScope(_lastFailure))
            {
                logger.LogWarning("Handling {EventType} {MessageId} from {Topic} [partition {Partition} @ offset {Offset}] was refused for now ({ErrorCode}, attempt {Attempt}); retrying in {Delay}",
                    eventType, messageId, Topic, result.Partition.Value, result.Offset.Value, _lastFailure.Code, attempt, _options.ConsumerRetryDelay);
            }

            return false;
        }
        catch (Exception ex)
        {
            message.Activity.SetStatus(ActivityStatusCode.Error);
            _lastFailure = InboxFailure.Unexpected(ex);
            using (BeginErrorScope(_lastFailure))
            {
                logger.LogError(ex, "Handling {EventType} {MessageId} from {Topic} [partition {Partition} @ offset {Offset}] failed (attempt {Attempt}); retrying in {Delay}",
                    eventType, messageId, Topic, result.Partition.Value, result.Offset.Value, attempt, _options.ConsumerRetryDelay);
            }

            return false;
        }
    }

    /// <summary>
    /// After the last allowed attempt: copies the message to <see cref="DeadLetterTopic"/> so the partition can go on.
    /// Not while the database is unreachable (every message would fail; that is an outage, not a bad message), and not
    /// when the copy cannot be sent (the message is retried and nothing is lost).
    /// </summary>
    /// <returns>True when the message is now in the dead-letter topic and its offset may be stored.</returns>
    internal async Task<bool> TryDeadLetterAsync(ConsumeResult<string, string> result, int attempt, CancellationToken cancellationToken)
    {
        if (_options.ConsumerMaxAttempts <= 0 || attempt < _options.ConsumerMaxAttempts)
        {
            return false;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        if (!await DatabaseAnswersAsync(scope.ServiceProvider, cancellationToken))
        {
            logger.LogWarning("Not dead-lettering {Topic} [partition {Partition} @ offset {Offset}] after {Attempt} attempts: the database does not answer, so it keeps being retried",
                Topic, result.Partition.Value, result.Offset.Value, attempt);
            return false;
        }

        // A new error id for the dead-letter line of an exception: it logs the exception once more, as the reason.
        var failure = _lastFailure is { Exception: not null } last ? last with { ErrorId = ErrorId.New().Value } : _lastFailure ?? InboxFailure.Unknown();
        return await DeadLetterAsync(result, attempt, failure, cancellationToken);
    }

    /// <summary>
    /// Copies the message to <see cref="DeadLetterTopic"/> with its headers, the dlq-* headers and the error headers
    /// (<see cref="MessageHeaders.ErrorCode"/>, <see cref="MessageHeaders.ErrorId"/>, <see cref="MessageHeaders.ErrorKind"/>).
    /// </summary>
    /// <returns>True when sent; false when the copy could not be sent (the message is retried and nothing is lost).</returns>
    private async Task<bool> DeadLetterAsync(ConsumeResult<string, string> result, int attempt, InboxFailure failure, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var headers = new Headers();
        foreach (var header in result.Message.Headers ?? [])
        {
            headers.Add(header.Key, header.GetValueBytes());
        }

        var errorId = failure.ErrorId ?? ErrorId.New().Value;
        var error = failure.Description.Length > 1000 ? failure.Description[..1000] : failure.Description;
        headers.Add(MessageHeaders.DeadLetterConsumerGroup, System.Text.Encoding.UTF8.GetBytes(_options.ConsumerGroupId));
        headers.Add(MessageHeaders.DeadLetterError, System.Text.Encoding.UTF8.GetBytes(error));
        headers.Add(MessageHeaders.DeadLetterAttempts, System.Text.Encoding.UTF8.GetBytes(attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        headers.Add(MessageHeaders.DeadLetterSource, System.Text.Encoding.UTF8.GetBytes($"{result.Topic}/{result.Partition.Value}/{result.Offset.Value}"));
        headers.Add(MessageHeaders.DeadLetterAtUtc, System.Text.Encoding.UTF8.GetBytes(timeProvider.GetUtcNow().UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
        headers.Add(MessageHeaders.ErrorCode, System.Text.Encoding.UTF8.GetBytes(failure.Code));
        headers.Add(MessageHeaders.ErrorId, System.Text.Encoding.UTF8.GetBytes(errorId));
        headers.Add(MessageHeaders.ErrorKind, System.Text.Encoding.UTF8.GetBytes(failure.Permanent ? MessageHeaders.ErrorKinds.Permanent : MessageHeaders.ErrorKinds.Transient));

        try
        {
            var producer = scope.ServiceProvider.GetRequiredService<KafkaProducer>();
            await producer.Producer.ProduceAsync(
                DeadLetterTopic,
                new Message<string, string> { Key = result.Message.Key, Value = result.Message.Value, Headers = headers },
                cancellationToken);
        }
        catch (ProduceException<string, string> ex)
        {
            logger.LogWarning("Could not dead-letter {Topic} [partition {Partition} @ offset {Offset}] to {DeadLetterTopic}: {Reason}; retrying the message",
                Topic, result.Partition.Value, result.Offset.Value, DeadLetterTopic, ex.Error.Reason);
            return false;
        }

        using (BeginErrorScope(failure with { ErrorId = errorId }))
        {
            if (failure.Permanent)
            {
                logger.LogWarning("Dead-lettered {EventType} {MessageId} from {Topic} [partition {Partition} @ offset {Offset}] to {DeadLetterTopic}: refused with {ErrorCode}",
                    result.Message.Headers?.GetString(MessageHeaders.EventType), result.Message.Headers?.GetString(MessageHeaders.MessageId),
                    Topic, result.Partition.Value, result.Offset.Value, DeadLetterTopic, failure.Code);
            }
            else
            {
                logger.LogError(failure.Exception, "Dead-lettered {EventType} {MessageId} from {Topic} [partition {Partition} @ offset {Offset}] to {DeadLetterTopic} after {Attempt} attempts",
                    result.Message.Headers?.GetString(MessageHeaders.EventType), result.Message.Headers?.GetString(MessageHeaders.MessageId),
                    Topic, result.Partition.Value, result.Offset.Value, DeadLetterTopic, attempt);
            }
        }

        _lastFailure = null;
        return true;
    }

    /// <summary>True when the service's database accepts a connection. Tests override it.</summary>
    internal virtual async Task<bool> DatabaseAnswersAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        try
        {
            return await services.GetRequiredService<TDbContext>().Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private IDisposable? BeginErrorScope() =>
        logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value });

    /// <summary>The failure's error id and code as fields of the lines that tell about it.</summary>
    private IDisposable? BeginErrorScope(InboxFailure failure) =>
        logger.BeginScope(new Dictionary<string, object>
        {
            [LogFields.ErrorId] = failure.ErrorId ?? ErrorId.New().Value,
            [LogFields.ErrorCode] = failure.Code,
        });

    private static bool IsPermanent(Result refusal) => refusal.Errors.All(e => !InboxHandling.IsTransient(e.Type));

    /// <summary>Consumers that take database locks can retain them through the inbox and outbox commit.</summary>
    protected virtual Task<IDbContextTransaction?> BeginDeliveryAsync(TDbContext db, CancellationToken cancellationToken) =>
        Task.FromResult<IDbContextTransaction?>(null);

    /// <summary>Processes the inbox receipt and business writes in a fresh dependency-injection scope for each invocation.</summary>
    protected virtual async Task ProcessAsync(ConsumeResult<string, string> result, string? eventType, string? messageIdHeader, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(messageIdHeader, out var messageId) || eventType is null)
        {
            using (BeginErrorScope())
            {
                logger.LogError("Skipping {Topic} [partition {Partition} @ offset {Offset}]: no message-id / event-type header",
                    Topic, result.Partition.Value, result.Offset.Value);
            }

            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        await using var transaction = await BeginDeliveryAsync(db, cancellationToken);
        if (await db.Set<InboxMessage>().AnyAsync(m => m.MessageId == messageId, cancellationToken))
        {
            logger.LogInformation("Skipping duplicate {EventType} {MessageId} (already handled)", eventType, messageId);
            return;
        }

        bool known;
        try
        {
            var handling = await HandleAsync(eventType, result.Message.Value, scope.ServiceProvider, cancellationToken);
            if (handling.Refusal is { } refusal)
            {
                // Nothing is saved (no inbox row either), so a replay from .dlq is handled normally.
                throw new InboxRefusalException(refusal);
            }

            known = handling.Known;
        }
        catch (JsonException ex)
        {
            // A message that can never be read would block the partition forever: record it and move on.
            using (BeginErrorScope())
            {
                logger.LogError(ex, "Skipping unreadable {EventType} {MessageId}", eventType, messageId);
            }

            known = false;
        }

        if (!known)
        {
            logger.LogWarning("No handler for {EventType} {MessageId} on {Topic}; skipped", eventType, messageId, Topic);
        }

        db.Set<InboxMessage>().Add(new InboxMessage(messageId, Topic, eventType, timeProvider.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        if (known)
        {
            await AfterSaveAsync(eventType, scope.ServiceProvider, cancellationToken);
        }

        logger.LogInformation("Consumed {EventType} {MessageId} from {Topic} [partition {Partition} @ offset {Offset}] key {Key}",
            eventType, messageId, Topic, result.Partition.Value, result.Offset.Value, result.Message.Key);
    }
}

/// <summary>A failed delivery as the dead-letter headers and logs tell it: never an exception's message.</summary>
internal sealed record InboxFailure(string Code, bool Permanent, string Description, Exception? Exception, string? ErrorId)
{
    /// <summary>An exception: <c>SYS-PLT-0001</c>, transient (retried), described by its type only.</summary>
    public static InboxFailure Unexpected(Exception exception) =>
        new(PlatformErrorCodes.Unexpected.Code, Permanent: false, exception.GetType().Name, exception, BB.Observability.Errors.ErrorId.New().Value);

    /// <summary>A handler's refusal: its first code (of the most severe kind for a transient one) and its English messages.</summary>
    public static InboxFailure Refused(Result refusal, bool permanent)
    {
        var first = permanent
            ? refusal.Errors[0]
            : refusal.Errors.First(e => InboxHandling.IsTransient(e.Type));
        return new InboxFailure(
            first.Code,
            permanent,
            string.Join(" ", refusal.Errors.Select(e => $"{e.Code}: {e.Message}")),
            Exception: null,
            first.ErrorId ?? BB.Observability.Errors.ErrorId.New().Value);
    }

    /// <summary>No failure was recorded (a dead letter without a failed attempt in this process).</summary>
    public static InboxFailure Unknown() => new(PlatformErrorCodes.Unexpected.Code, Permanent: false, "unknown", null, null);
}
