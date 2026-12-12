using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;
using Sales.Application.Features.Warehouses;
using Sales.Application.Features.Warehouses.Queries.ListWarehouses;
using Sales.Application.Permissions;

namespace Sales.Api.Endpoints.Warehouses;

/// <summary>Read-only HTTP surface of Sales' warehouse copies (Inventory owns warehouses; Kafka keeps this copy current).</summary>
public static class WarehouseEndpoints
{
    // The copy exists for the customer form (default warehouse), so reading it needs Sales.Customers.View.
    public static IEndpointRouteBuilder MapWarehouseEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/warehouses").WithTags("Warehouses");

        group.MapGet("/", ListWarehouses)
            .WithName("ListSalesWarehouses")
            .WithSummary("List warehouses (copy from Inventory)")
            .WithDescription("Active warehouses ordered by code, as received from Inventory on Kafka topic `inventory.warehouses.v1`. "
                + "Used to pick a customer's default warehouse. Changes made in Inventory show up here after the event is consumed (about a second).")
            .RequirePermission(SalesPermissions.CustomersView);

        return app;
    }

    private static async Task<Ok<IReadOnlyList<WarehouseDto>>> ListWarehouses(ListWarehousesQueryHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.Handle(new ListWarehousesQuery(), cancellationToken));
}
