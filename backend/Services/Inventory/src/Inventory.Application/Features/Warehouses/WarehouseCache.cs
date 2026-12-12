namespace Inventory.Application.Features.Warehouses;

/// <summary>
/// Cache tag of every cached warehouse read (by id and list), docs/plans/CACHING-REALTIME-PLAN.md §5. The command handlers
/// invalidate it after their commit; the read side (Infrastructure) puts it on each entry.
/// </summary>
public static class WarehouseCache
{
    public const string Tag = "inventory:warehouses";
}
