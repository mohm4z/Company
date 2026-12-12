using System.Text.Json;
using BB.Messaging;
using BB.Observability;
using BB.Observability.Errors;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Notification.Contracts;
using Notification.Contracts.Events;

namespace Notification.Api.Messaging.Consumers;

/// <summary>
/// Reads <see cref="RealtimeTopics.Changes"/> as the one consumer group of every Notification pod
/// (<see cref="NotificationOptions.ConsumerGroupId"/>, <c>notification-realtime</c>), so each message is forwarded once,
/// and hands it to <see cref="RealtimeDispatcher"/> (docs/plans/CACHING-REALTIME-PLAN.md §6 "Kafka → hub").
/// <list type="bullet">
/// <item>No inbox table: a duplicate only makes clients refetch twice.</item>
/// <item>The offset is stored <b>after</b> the message was sent and committed in the background, like
/// <c>KafkaInboxConsumer</c>: a crash before the send means the message comes again, never that it is skipped.</item>
/// <item>A new group starts at the end of the topic: old changes are of no use to anyone connected now.</item>
/// </list>
/// Each message is handled inside its <c>traceparent</c> trace and a logger scope with the Kafka fields.
/// </summary>
internal sealed class RealtimeChangesConsumer(
    RealtimeDispatcher dispatcher,
    IOptions<KafkaOptions> kafkaOptions,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider,
    ILogger<RealtimeChangesConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    // Consume() blocks, so the loop gets its own thread instead of holding up the host's start.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
                {
                    logger.LogError(ex, "Reading {Topic} failed; starting again in {Delay}", RealtimeTopics.Changes, RetryDelay);
                }
            }

            try
            {
                await Task.Delay(RetryDelay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var groupId = options.Value.ConsumerGroupId;
        var config = new ConsumerConfig
        {
            GroupId = groupId,
            AutoOffsetReset = AutoOffsetReset.Latest,
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false,
        }.WithPlatformSettings(kafkaOptions.Value);

        using var consumer = new ConsumerBuilder<string, string>(config)
            .SetErrorHandler((_, error) => logger.LogWarning("Kafka consumer ({Topic}): {Reason}", RealtimeTopics.Changes, error.Reason))
            .SetPartitionsAssignedHandler((_, partitions) =>
                logger.LogInformation("Consumer group {Group} got {Topic} partitions [{Partitions}]",
                    groupId, RealtimeTopics.Changes, string.Join(", ", partitions.Select(p => p.Partition.Value))))
            .Build();

        consumer.Subscribe(RealtimeTopics.Changes);
        logger.LogInformation("Consuming {Topic} as group {Group}", RealtimeTopics.Changes, groupId);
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
                    logger.LogWarning("Kafka consume error on {Topic}: {Reason}", RealtimeTopics.Changes, ex.Error.Reason);
                    continue;
                }

                if (result?.Message is null)
                {
                    continue;
                }

                await HandleAsync(result, stoppingToken);
                consumer.StoreOffset(result);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<string, string> result, CancellationToken stoppingToken)
    {
        using var message = MessageTracing.BeginConsume(logger, result, RealtimeTopics.Changes);
        RealtimeChange? change;
        try
        {
            change = JsonSerializer.Deserialize<RealtimeChange>(result.Message.Value, MessageHeaders.JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Skipping unreadable realtime change [partition {Partition} @ offset {Offset}]",
                result.Partition.Value, result.Offset.Value);
            return;
        }

        if (change is null)
        {
            return;
        }

        await dispatcher.DispatchAsync(change, stoppingToken);
    }
}
