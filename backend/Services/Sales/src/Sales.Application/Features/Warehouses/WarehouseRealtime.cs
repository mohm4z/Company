namespace Sales.Application.Features.Warehouses;

/// <summary>
/// The realtime topic of Sales' warehouse copies (docs/plans/CACHING-REALTIME-PLAN.md §6). The projection handler sends a thin
/// "changed" message on it in the same save as the copy, so screens that read the copy refetch after it was updated (not
/// when Inventory changed, which may be earlier). Declared with its permission in <c>Sales.Api</c>.
/// </summary>
public static class WarehouseRealtime
{
    public const string Topic = "sales.warehouses";

    public const string EntityType = "Warehouse";
}
