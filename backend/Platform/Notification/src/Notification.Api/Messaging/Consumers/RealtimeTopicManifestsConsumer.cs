using System.Text.Json;
using BB.Messaging;
using BB.Observability;
using BB.Observability.Errors;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Notification.Api.Topics;
using Notification.Contracts;
using Notification.Contracts.Events;

namespace Notification.Api.Messaging.Consumers;

/// <summary>
/// Fills <see cref="RealtimeTopicCatalog"/> from the compacted topic <see cref="RealtimeTopics.Manifests"/>, the same way
/// <c>Platform.Authorization.Client</c> reads the permission snapshots:
/// <list type="bullet">
/// <item>every pod reads <b>every</b> partition from the beginning (assigned, no consumer group, nothing committed);</item>
/// <item>when every partition reached its end once, the catalog is ready (readiness check, subscriptions);</item>
/// <item>then it keeps reading: a service that starts with a new topic is known within about a second.</item>
/// </list>
/// If Kafka cannot be reached the catalog stays empty and every subscription is <c>unknown</c>: fail closed.
/// </summary>
internal sealed class RealtimeTopicManifestsConsumer(
    RealtimeTopicCatalog catalog,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<RealtimeTopicManifestsConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly KafkaOptions _options = options.Value;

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
                    logger.LogError(ex, "Reading {Topic} failed; starting again in {Delay}", RealtimeTopics.Manifests, RetryDelay);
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
            GroupId = $"{_options.ClientId}-realtime-topics",
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnablePartitionEof = true,
        }.WithPlatformSettings(_options);

        using var consumer = new ConsumerBuilder<string, string?>(config)
            .SetErrorHandler((_, error) => logger.LogWarning("Kafka consumer ({Topic}): {Reason}", RealtimeTopics.Manifests, error.Reason))
            .Build();

        consumer.Assign(partitions.Select(p => new TopicPartitionOffset(RealtimeTopics.Manifests, p, Offset.Beginning)));
        var pending = partitions.ToHashSet();
        logger.LogInformation("Reading {Topic} from the beginning ({Count} partitions)", RealtimeTopics.Manifests, partitions.Count);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var result = consumer.Consume(stoppingToken);
                if (result is null)
                {
                    continue;
                }

                if (result.IsPartitionEOF)
                {
                    if (pending.Remove(result.Partition) && pending.Count == 0 && !catalog.IsReady)
                    {
                        catalog.MarkReady();
                        logger.LogInformation("Realtime topics ready: {TopicCount} topics of {ServiceCount} services from {Topic}",
                            catalog.TopicCount, catalog.ServiceCount, RealtimeTopics.Manifests);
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

    private void Apply(ConsumeResult<string, string?> result)
    {
        using var message = MessageTracing.BeginConsume(logger, result, RealtimeTopics.Manifests);
        var service = result.Message.Key;
        if (!RealtimeTopicName.IsValidService(service))
        {
            logger.LogWarning("Skipping {Topic} [partition {Partition} @ offset {Offset}]: key is not a service name",
                RealtimeTopics.Manifests, result.Partition.Value, result.Offset.Value);
            return;
        }

        if (result.Message.Value is null)
        {
            catalog.Remove(service);
            return;
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<RealtimeTopicManifest>(result.Message.Value, MessageHeaders.JsonOptions);
            if (manifest is null || manifest.Service != service)
            {
                throw new JsonException("Empty manifest, or its service differs from the key.");
            }

            var rejected = catalog.Apply(manifest);
            if (rejected.Count > 0)
            {
                logger.LogWarning("Ignored realtime topics of {Service} that are not its own or have no permission: {Topics}",
                    service, string.Join(", ", rejected));
            }

            if (catalog.IsReady)
            {
                logger.LogInformation("Realtime topics of {Service} updated (version {Version}, {Count} topics)",
                    service, manifest.Version, manifest.Topics.Count - rejected.Count);
            }
        }
        catch (JsonException ex)
        {
            using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = ErrorId.New().Value }))
            {
                logger.LogError(ex, "Skipping unreadable realtime topic manifest of {Service} [partition {Partition} @ offset {Offset}]",
                    service, result.Partition.Value, result.Offset.Value);
            }
        }
    }

    private List<Partition> GetPartitions()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig().WithPlatformSettings(_options)).Build();
        var metadata = admin.GetMetadata(RealtimeTopics.Manifests, TimeSpan.FromSeconds(10));
        var topic = metadata.Topics.SingleOrDefault(t => t.Topic == RealtimeTopics.Manifests);
        if (topic is null || topic.Error.IsError || topic.Partitions.Count == 0)
        {
            throw new InvalidOperationException(
                $"Topic {RealtimeTopics.Manifests} not found ({topic?.Error.Reason ?? "no metadata"}). It is created by docker-compose.kafka.yml.");
        }

        return [.. topic.Partitions.Select(p => new Partition(p.PartitionId))];
    }
}
