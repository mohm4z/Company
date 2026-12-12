using BB.Application.Caching;
using BB.Application.Realtime;
using Inventory.Contracts.IntegrationEvents;
using Sales.Application.Abstractions;
using Sales.Application.Features.Warehouses;
using Sales.Domain.Warehouses;

namespace Sales.Application.IntegrationEventHandlers.Inventory;

/// <summary>
/// Keeps Sales' warehouse copies in step with Inventory's warehouse events (topic <c>inventory.warehouses.v1</c>).
/// Called by the Kafka consumer, which saves the changes together with its inbox row: do not call SaveChanges here.
/// The consumer calls <see cref="AfterSaveAsync"/> once that save committed.
/// <para>
/// Each handled event also queues a <c>sales.warehouses</c> realtime change in Sales' outbox, in the same save as the copy,
/// so screens reading the copy refetch only after it changed (docs/plans/CACHING-REALTIME-PLAN.md §6).
/// </para>
/// </summary>
public sealed class WarehouseEventsHandler(IWarehouseRepository warehouses, IClock clock, ICacheInvalidator cache, IRealtimeNotifier realtime)
{
    public async Task Handle(WarehouseCreated e, CancellationToken cancellationToken)
    {
        await UpsertAsync(e.WarehouseId, e.Code, e.Name, e.Location, e.OccurredAtUtc, cancellationToken);
        Changed(e.WarehouseId, RealtimeKind.Created);
    }

    /// <summary>Also the "republish" snapshot: creates the copy if Sales has never seen this warehouse.</summary>
    public async Task Handle(WarehouseUpdated e, CancellationToken cancellationToken)
    {
        await UpsertAsync(e.WarehouseId, e.Code, e.Name, e.Location, e.OccurredAtUtc, cancellationToken);
        Changed(e.WarehouseId, RealtimeKind.Updated);
    }

    public async Task Handle(WarehouseDeleted e, CancellationToken cancellationToken)
    {
        var warehouse = await warehouses.GetByIdAsync(new WarehouseId(e.WarehouseId), cancellationToken);
        warehouse?.MarkRemoved(e.OccurredAtUtc, clock.UtcNow);
        Changed(e.WarehouseId, RealtimeKind.Deleted);
    }

    /// <summary>After the consumer committed the change (and its inbox row): drop the cached warehouse list on every Sales pod.</summary>
    public Task AfterSaveAsync() => cache.InvalidateAsync(WarehouseCache.Tag);

    private void Changed(Guid warehouseId, string kind) =>
        realtime.Changed(WarehouseRealtime.Topic, WarehouseRealtime.EntityType, warehouseId.ToString(), kind);

    private async Task UpsertAsync(Guid id, string code, string name, string location, DateTime occurredAtUtc, CancellationToken cancellationToken)
    {
        var warehouseId = new WarehouseId(id);
        var warehouse = await warehouses.GetByIdAsync(warehouseId, cancellationToken);
        if (warehouse is null)
        {
            warehouses.Add(Warehouse.FromInventory(warehouseId, code, name, location, occurredAtUtc, clock.UtcNow));
        }
        else
        {
            warehouse.ApplyChange(code, name, location, occurredAtUtc, clock.UtcNow);
        }
    }
}
