using BB.Application.Caching;
using BB.Application.Realtime;
using Inventory.Contracts.IntegrationEvents;
using Sales.Application.Abstractions;
using Sales.Application.Features.Warehouses;
using Sales.Application.IntegrationEventHandlers.Inventory;
using Sales.Domain.Warehouses;

namespace Sales.Application.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §5 rule 2 for a projection: applying an event never touches the cache (the consumer
/// has not saved yet); <see cref="WarehouseEventsHandler.AfterSaveAsync"/>, called after the inbox save, invalidates
/// <c>sales:warehouses</c>. §6: every applied event queues a <c>sales.warehouses</c> realtime change in the same save.
/// </summary>
public sealed class WarehouseProjectionCacheTests
{
    private readonly FakeInvalidator _cache = new();
    private readonly FakeWarehouses _warehouses = new();
    private readonly FakeRealtime _realtime = new();

    [Fact]
    public async Task Applying_events_does_not_invalidate_before_the_save()
    {
        var handler = Handler();
        var id = Guid.NewGuid();
        var at = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

        await handler.Handle(new WarehouseCreated(id, "WH-RUH-01", "Riyadh", "Riyadh", at), CancellationToken.None);
        await handler.Handle(new WarehouseUpdated(id, "WH-RUH-01", "Riyadh North", "Riyadh", at.AddMinutes(1)), CancellationToken.None);
        await handler.Handle(new WarehouseDeleted(id, "WH-RUH-01", at.AddMinutes(2)), CancellationToken.None);

        Assert.Empty(_cache.Tags);
    }

    [Fact]
    public async Task Every_applied_event_queues_a_sales_warehouses_change()
    {
        var handler = Handler();
        var id = Guid.NewGuid();
        var at = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

        await handler.Handle(new WarehouseCreated(id, "WH-RUH-01", "Riyadh", "Riyadh", at), CancellationToken.None);
        await handler.Handle(new WarehouseUpdated(id, "WH-RUH-01", "Riyadh North", "Riyadh", at.AddMinutes(1)), CancellationToken.None);
        await handler.Handle(new WarehouseDeleted(id, "WH-RUH-01", at.AddMinutes(2)), CancellationToken.None);

        Assert.Equal(
            [$"sales.warehouses Warehouse {id} Created", $"sales.warehouses Warehouse {id} Updated", $"sales.warehouses Warehouse {id} Deleted"],
            _realtime.Changes);
        Assert.Equal("sales.warehouses", WarehouseRealtime.Topic);
    }

    [Fact]
    public async Task After_the_save_the_warehouse_list_is_invalidated()
    {
        await Handler().AfterSaveAsync();

        Assert.Equal([WarehouseCache.Tag], _cache.Tags);
        Assert.Equal("sales:warehouses", WarehouseCache.Tag);
    }

    private WarehouseEventsHandler Handler() => new(_warehouses, new FakeClock(), _cache, _realtime);

    private sealed class FakeInvalidator : ICacheInvalidator
    {
        public List<string> Tags { get; } = [];

        public Task InvalidateAsync(params string[] tags)
        {
            Tags.AddRange(tags);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRealtime : IRealtimeNotifier
    {
        public List<string> Changes { get; } = [];

        public void Changed(string topic, string entityType, string? entityId, string kind, Guid? userId = null) =>
            Changes.Add($"{topic} {entityType} {entityId} {kind}");
    }

    private sealed class FakeWarehouses : IWarehouseRepository
    {
        private readonly List<Warehouse> _items = [];

        public Task<Warehouse?> GetByIdAsync(WarehouseId id, CancellationToken cancellationToken) =>
            Task.FromResult(_items.FirstOrDefault(w => w.Id == id));

        public void Add(Warehouse warehouse) => _items.Add(warehouse);
    }

    private sealed class FakeClock : IClock
    {
        public DateTime UtcNow => new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    }
}
