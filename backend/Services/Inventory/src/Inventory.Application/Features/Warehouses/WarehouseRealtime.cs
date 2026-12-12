namespace Inventory.Application.Features.Warehouses;

/// <summary>
/// The realtime topic of warehouses (docs/plans/CACHING-REALTIME-PLAN.md §6): the command handlers send a thin "changed" message
/// on it through the outbox, clients subscribed to it refetch. Declared with its permissions in <c>Inventory.Api</c>.
/// </summary>
public static class WarehouseRealtime
{
    public const string Topic = "inventory.warehouses";

    public const string EntityType = "Warehouse";
}
