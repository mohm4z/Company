namespace Sales.Application.Features.Warehouses;

/// <summary>
/// Cache tag of the cached warehouse list (Sales' copy), docs/plans/CACHING-REALTIME-PLAN.md §5. The projection
/// (<c>WarehouseEventsHandler</c>) invalidates it after the inbox save; the read side (Infrastructure) puts it on the entry.
/// </summary>
public static class WarehouseCache
{
    public const string Tag = "sales:warehouses";
}
