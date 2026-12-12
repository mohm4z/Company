using System.Text.Json;
using BB.Messaging;
using BB.Messaging.Inbox;
using Inventory.Contracts;
using Inventory.Contracts.IntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sales.Application.IntegrationEventHandlers.Inventory;
using Sales.Infrastructure.Persistence;

namespace Sales.Infrastructure.Messaging.Consumers;

/// <summary>
/// Reads Inventory's warehouse events from Kafka (consumer group from <c>Kafka:ConsumerGroupId</c>) and hands each
/// one to <see cref="WarehouseEventsHandler"/>. De-duplication, transaction and retries come from the base class.
/// </summary>
internal sealed class InventoryWarehouseEventsConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<InventoryWarehouseEventsConsumer> logger)
    : KafkaInboxConsumer<SalesDbContext>(scopeFactory, options, timeProvider, logger)
{
    protected override string Topic => Topics.Warehouses;

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        var handler = services.GetRequiredService<WarehouseEventsHandler>();
        switch (eventType)
        {
            case nameof(WarehouseCreated):
                await handler.Handle(Read<WarehouseCreated>(payload), cancellationToken);
                return true;
            case nameof(WarehouseUpdated):
                await handler.Handle(Read<WarehouseUpdated>(payload), cancellationToken);
                return true;
            case nameof(WarehouseDeleted):
                await handler.Handle(Read<WarehouseDeleted>(payload), cancellationToken);
                return true;
            default:
                return false;
        }
    }

    protected override Task AfterSaveAsync(string eventType, IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<WarehouseEventsHandler>().AfterSaveAsync();

    private static T Read<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, MessageHeaders.JsonOptions) ?? throw new JsonException($"Empty {typeof(T).Name} payload.");
}
