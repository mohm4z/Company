using System.Text.Json;
using AuthZ.Contracts;
using AuthZ.Contracts.Events;
using BB.Messaging;
using BB.Observability;
using BB.Observability.Errors;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Authorization.Client.Cache;

/// <summary>
/// Fills <see cref="PermissionCache"/> from the compacted topic <c>authz.effective-permissions.v1</c>.
/// <list type="bullet">
/// <item>Every instance reads <b>every</b> partition from the beginning (assigned, no consumer group, nothing committed):
/// each instance needs every user's snapshot, and compaction keeps the latest one per user.</item>
/// <item>When every partition has reached its end once, the cache is ready (readiness check, enforcement).</item>
/// <item>Then it keeps reading: an access change reaches the cache within about a second, with no new sign-in.</item>
/// </list>
/// If Kafka cannot be reached the cache stays cold and every permission check fails (403): fail closed.
/// <para>
/// Each record is applied inside the trace of its <c>traceparent</c> header (the role change that caused it) and a logger
/// scope with the Kafka fields (<c>labels.kafka_topic</c>, …), like <c>KafkaInboxConsumer</c>
/// (docs/plans/LOGGING-PLAN.md §7). Its error handling is unchanged.
/// </para>
/// </summary>
internal sealed class SnapshotConsumer(
    PermissionCache cache,
    IOptions<KafkaOptions> options,
    IOptions<PermissionCacheOptions> cacheOptions,
    TimeProvider timeProvider,
    ILogger<SnapshotConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Longest a <c>Consume</c> call blocks, so the caught-up check runs even when nothing arrives.</summary>
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(1);

    private readonly KafkaOptions _options = options.Value;
    private readonly PermissionCacheOptions _cacheOptions = cacheOptions.Value;

    // Consume() blocks, so the loop gets its own thread instead of holding up the host's start.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Consume(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
                {
                    logger.LogError(ex, "Reading {Topic} failed; starting again in {Delay}", Topics.EffectivePermissions, RetryDelay);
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

    private void Consume(CancellationToken stoppingToken)
    {
        var partitions = GetPartitions();
        var config = new ConsumerConfig
        {
            // Required by the client; never joined (partitions are assigned) and nothing is committed.
            GroupId = $"{_options.ClientId}-permission-cache",
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnablePartitionEof = true,
        }.WithPlatformSettings(_options);

        using var consumer = new ConsumerBuilder<string, string?>(config)
            .SetErrorHandler((_, error) => logger.LogWarning("Kafka consumer ({Topic}): {Reason}", Topics.EffectivePermissions, error.Reason))
            .Build();

        consumer.Assign(partitions.Select(p => new TopicPartitionOffset(Topics.EffectivePermissions, p, Offset.Beginning)));
        var pending = partitions.ToHashSet();
        logger.LogInformation("Reading {Topic} from the beginning ({Count} partitions)", Topics.EffectivePermissions, partitions.Count);

        var nextCheck = timeProvider.GetUtcNow();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var result = consumer.Consume(PollTimeout);
                if (cache.IsReady && timeProvider.GetUtcNow() >= nextCheck)
                {
                    CheckCaughtUp(consumer, partitions);
                    nextCheck = timeProvider.GetUtcNow() + _cacheOptions.CheckInterval;
                }

                if (result is null)
                {
                    continue;
                }

                if (result.IsPartitionEOF)
                {
                    if (pending.Remove(result.Partition) && pending.Count == 0 && !cache.IsReady)
                    {
                        cache.MarkCaughtUp(timeProvider.GetUtcNow());
                        cache.MarkReady();
                        logger.LogInformation("Permission cache ready: {Count} users from {Topic}", cache.Count, Topics.EffectivePermissions);
                    }

                    continue;
                }

                Apply(result);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    /// <summary>
    /// Round-2 A-06: asks the broker for the end of every partition and compares it with this consumer's position. Only
    /// when every partition is read to its end is the cache marked caught up; a broker that does not answer, or a
    /// consumer that stopped moving, leaves the mark where it was until readiness reports the cache stale.
    /// </summary>
    internal void CheckCaughtUp(IConsumer<string, string?> consumer, IReadOnlyCollection<Partition> partitions)
    {
        try
        {
            foreach (var partition in partitions)
            {
                var topicPartition = new TopicPartition(Topics.EffectivePermissions, partition);
                var watermarks = consumer.QueryWatermarkOffsets(topicPartition, TimeSpan.FromSeconds(5));
                var position = consumer.Position(topicPartition);
                var next = position == Offset.Unset ? watermarks.Low : position;
                if (next < watermarks.High)
                {
                    logger.LogDebug("{Topic} [partition {Partition}] behind: at {Position}, end {High}",
                        Topics.EffectivePermissions, partition.Value, next.Value, watermarks.High.Value);
                    return;
                }
            }

            cache.MarkCaughtUp(timeProvider.GetUtcNow());
        }
        catch (KafkaException ex)
        {
            logger.LogWarning("Cannot confirm {Topic} is caught up: {Reason}", Topics.EffectivePermissions, ex.Error.Reason);
        }
    }

    private void Apply(ConsumeResult<string, string?> result)
    {
        using var message = MessageTracing.BeginConsume(logger, result, Topics.EffectivePermissions);

        if (!Guid.TryParse(result.Message.Key, out var userId))
        {
            logger.LogWarning("Skipping {Topic} [partition {Partition} @ offset {Offset}]: key is not a user id",
                Topics.EffectivePermissions, result.Partition.Value, result.Offset.Value);
            return;
        }

        if (result.Message.Value is null)
        {
            cache.Remove(userId);
            return;
        }

        try
        {
            var snapshot = JsonSerializer.Deserialize<EffectivePermissionsSnapshot>(result.Message.Value, MessageHeaders.JsonOptions);
            if (snapshot is null || snapshot.UserId != userId)
            {
                throw new JsonException("Empty snapshot, or its user id differs from the key.");
            }

            if (cache.Apply(snapshot) && cache.IsReady)
            {
                logger.LogInformation("Permissions of user {UserId} updated (version {Version}, {Count} permissions)",
                    userId, snapshot.Version, snapshot.Permissions.Count);
            }
        }
        catch (JsonException ex)
        {
            using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
            {
                logger.LogError(ex, "Skipping unreadable snapshot of user {UserId} [partition {Partition} @ offset {Offset}]",
                    userId, result.Partition.Value, result.Offset.Value);
            }
        }
    }

    private List<Partition> GetPartitions()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig().WithPlatformSettings(_options)).Build();
        var metadata = admin.GetMetadata(Topics.EffectivePermissions, TimeSpan.FromSeconds(10));
        var topic = metadata.Topics.SingleOrDefault(t => t.Topic == Topics.EffectivePermissions);
        if (topic is null || topic.Error.IsError || topic.Partitions.Count == 0)
        {
            throw new InvalidOperationException(
                $"Topic {Topics.EffectivePermissions} not found ({topic?.Error.Reason ?? "no metadata"}). It is created by docker-compose.kafka.yml.");
        }

        return [.. topic.Partitions.Select(p => new Partition(p.PartitionId))];
    }
}
