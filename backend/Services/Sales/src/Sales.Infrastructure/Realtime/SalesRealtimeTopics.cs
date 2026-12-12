using Platform.Notification.Client.Topics;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Warehouses;
using Sales.Application.Permissions;

namespace Sales.Infrastructure.Realtime;

/// <summary>
/// Realtime topics of the Sales service and who may subscribe (docs/plans/CACHING-REALTIME-PLAN.md §6, decision D12): the
/// same permissions as the reads they refresh (<c>GET /warehouses</c> needs <see cref="SalesPermissions.CustomersView"/>).
/// Both hosts declare them (their use cases write realtime changes through the outbox); only <c>Sales.Api</c> publishes
/// them to Notification (docs/plans/BACKGROUND-JOBS-PLAN.md D13).
/// </summary>
public static class SalesRealtimeTopics
{
    public const string Service = "sales";

    public static void Declare(RealtimeTopicsRegistry topics) => topics
        .Topic(WarehouseRealtime.Topic, SalesPermissions.CustomersView)
        .Topic(CustomerRealtime.Topic, SalesPermissions.CustomersView);
}
