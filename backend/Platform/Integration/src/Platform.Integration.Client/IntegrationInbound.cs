using System.Globalization;
using System.Text.Json;
using BB.Messaging;
using BB.Messaging.Inbox;
using Google.Protobuf;
using Integration.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client;

/// <summary>An inbound partner event of a capability, as a subscriber gets it (docs/plans/INTEGRATION-PLAN.md §9 step 6).</summary>
/// <param name="ReceiptId">Integration's receipt: the same when an operator replays the message (de-duplicate on it).</param>
public sealed record IntegrationInboundEvent<TEvent>(
    Guid ReceiptId, string PartnerId, string EventType, string EventId, string CapabilityId, TEvent Event, DateTime ReceivedAtUtc)
    where TEvent : class;

/// <summary>
/// Handles one inbound event type. Called inside the inbox consumer's scope: change the service's entities and let the
/// consumer save them with its inbox row (do not call SaveChanges); <see cref="AfterSaveAsync"/> runs after that save.
/// </summary>
public interface IIntegrationInboundHandler<TEvent>
    where TEvent : class
{
    Task HandleAsync(IntegrationInboundEvent<TEvent> inbound, CancellationToken cancellationToken);

    /// <summary>After the save committed (cache invalidation and the like). Keep it to work that does not throw.</summary>
    Task AfterSaveAsync(IntegrationInboundEvent<TEvent> inbound, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Which capability's topic a handler of <typeparamref name="TEvent"/> reads.</summary>
internal sealed record IntegrationInboundRegistration<TEvent>(string CapabilityId)
    where TEvent : class, IMessage<TEvent>, new();

/// <summary>
/// Reads <c>integration.inbound.&lt;capability&gt;.v1</c> with the inbox de-duplication, retries and dead-lettering of
/// <see cref="KafkaInboxConsumer{TDbContext}"/> (consumer group <c>Kafka:ConsumerGroupId</c>) and hands each event of
/// <typeparamref name="TEvent"/> to its handler. Other message types on the topic are skipped.
/// </summary>
internal sealed class IntegrationInboundConsumer<TDbContext, TEvent>(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> kafka,
    IOptions<IntegrationClientOptions> client,
    IntegrationInboundRegistration<TEvent> registration,
    TimeProvider timeProvider,
    ILogger<IntegrationInboundConsumer<TDbContext, TEvent>> logger)
    : KafkaInboxConsumer<TDbContext>(scopeFactory, kafka, timeProvider, logger)
    where TDbContext : DbContext
    where TEvent : class, IMessage<TEvent>, new()
{
    // Fields a newer contract adds are ignored, so the producer can grow the message first.
    private static readonly JsonParser Json = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));
    private static readonly string MessageType = new TEvent().Descriptor.FullName;

    protected override string Topic => string.Format(CultureInfo.InvariantCulture, client.Value.InboundTopicFormat, registration.CapabilityId);

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (eventType != nameof(IntegrationInboundEvent))
        {
            return false;
        }

        var envelope = JsonSerializer.Deserialize<IntegrationInboundEvent>(payload, MessageHeaders.JsonOptions)
            ?? throw new JsonException("Empty IntegrationInboundEvent.");
        if (envelope.MessageType != MessageType)
        {
            return false;
        }

        var inbound = new IntegrationInboundEvent<TEvent>(
            envelope.ReceiptId, envelope.PartnerId, envelope.EventType, envelope.EventId, envelope.CapabilityId,
            Json.Parse<TEvent>(envelope.Payload), envelope.ReceivedAtUtc);
        var handler = services.GetRequiredService<IIntegrationInboundHandler<TEvent>>();
        await handler.HandleAsync(inbound, cancellationToken);
        services.GetRequiredService<AfterSaveSlot>().Action = token => handler.AfterSaveAsync(inbound, token);
        return true;
    }

    protected override Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<AfterSaveSlot>().Action?.Invoke(cancellationToken) ?? Task.CompletedTask;

    /// <summary>For tests: the topic this consumer reads.</summary>
    internal string TopicForTests => Topic;

    /// <summary>For tests: one message through HandleAsync and AfterSaveAsync without Kafka or a database.</summary>
    internal async Task<bool> HandleForTestsAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        var known = (await HandleAsync(eventType, payload, services, cancellationToken)).Known;
        if (known)
        {
            await AfterSaveAsync(eventType, services, cancellationToken);
        }

        return known;
    }
}
