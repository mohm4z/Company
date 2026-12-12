using Inventory.Application.Features.Warehouses;
using Inventory.Application.Permissions;
using Platform.Notification.Client.Topics;

namespace Inventory.Infrastructure.Realtime;

/// <summary>
/// Realtime topics of the Inventory service and who may subscribe (docs/plans/CACHING-REALTIME-PLAN.md §6, decision D12): the
/// same permissions as the reads they refresh. Both hosts declare them (their use cases write realtime changes through
/// the outbox); only <c>Inventory.Api</c> publishes them to Notification (docs/plans/BACKGROUND-JOBS-PLAN.md D13).
/// </summary>
public static class InventoryRealtimeTopics
{
    public const string Service = "inventory";

    public static void Declare(RealtimeTopicsRegistry topics) => topics
        .Topic(WarehouseRealtime.Topic, InventoryPermissions.WarehousesView, InventoryPermissions.WarehousesManage);
}
