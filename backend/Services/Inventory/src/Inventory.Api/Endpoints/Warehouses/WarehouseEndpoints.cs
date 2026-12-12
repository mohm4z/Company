using System.ComponentModel;
using BB.Application.Paging;
using BB.Web;
using BB.Web.Idempotency;
using Inventory.Application.Permissions;
using Inventory.Api.Requests;
using Inventory.Application.Features.Warehouses;
using Inventory.Application.Features.Warehouses.Commands.CreateWarehouse;
using Inventory.Application.Features.Warehouses.Commands.DeleteWarehouse;
using Inventory.Application.Features.Warehouses.Commands.RepublishWarehouses;
using Inventory.Application.Features.Warehouses.Commands.UpdateWarehouse;
using Inventory.Application.Features.Warehouses.Queries.GetWarehouseById;
using Inventory.Application.Features.Warehouses.Queries.ListWarehouses;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Inventory.Api.Endpoints.Warehouses;

/// <summary>HTTP surface of the Warehouses feature. Thin: binds input, calls the use-case handler, maps the result.</summary>
public static class WarehouseEndpoints
{
    // Reads need Inventory.Warehouses.View (or Manage: who may change may also read), changes Inventory.Warehouses.Manage (docs/plans/AUTH-PLAN.md §7).
    public static IEndpointRouteBuilder MapWarehouseEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/warehouses").WithTags("Warehouses");

        group.MapGet("/", ListWarehouses)
            .WithName("ListWarehouses")
            .WithSummary("List warehouses")
            .WithDescription("One page of warehouses ordered by code. `search` matches code, name or location (case-insensitive).")
            .RequirePermission(InventoryPermissions.WarehousesView, InventoryPermissions.WarehousesManage);

        group.MapGet("/{id:guid}", GetWarehouseById)
            .WithName("GetWarehouseById")
            .WithSummary("Get a warehouse")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(InventoryPermissions.WarehousesView, InventoryPermissions.WarehousesManage);

        group.MapPost("/", CreateWarehouse)
            .WithIdempotency()
            .WithName("CreateWarehouse")
            .WithSummary("Create a warehouse")
            .WithDescription("Code, name and location are required. The code is stored upper-case and must be unique. "
                + "400: invalid fields (`errors` is keyed by field). 409: the code is already used.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .RequirePermission(InventoryPermissions.WarehousesManage);

        group.MapPut("/{id:guid}", UpdateWarehouse)
            .WithName("UpdateWarehouse")
            .WithSummary("Update a warehouse")
            .WithDescription("Replaces code, name and location. Same rules as create.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .RequirePermission(InventoryPermissions.WarehousesManage);

        group.MapDelete("/{id:guid}", DeleteWarehouse)
            .WithName("DeleteWarehouse")
            .WithSummary("Delete a warehouse")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(InventoryPermissions.WarehousesManage);

        group.MapPost("/republish", RepublishWarehouses)
            .WithName("RepublishWarehouses")
            .WithSummary("Republish every warehouse to Kafka")
            .WithDescription("Queues a `WarehouseUpdated` event for each warehouse on topic `inventory.warehouses.v1`, "
                + "so consumers (e.g. Sales) can rebuild their copy. Returns how many events were queued.")
            .RequirePermission(InventoryPermissions.WarehousesManage);

        return app;
    }

    private static async Task<Ok<PagedResult<WarehouseDto>>> ListWarehouses(
        [Description("Text to look for in code, name or location.")] string? search,
        [Description("1-based page number. Default 1.")] int? page,
        [Description("Rows per page, 1-100. Default 10.")] int? pageSize,
        ListWarehousesQueryHandler handler,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.Handle(new ListWarehousesQuery(search, page ?? 1, pageSize ?? 10), cancellationToken));

    private static async Task<Results<Ok<WarehouseDto>, ProblemHttpResult>> GetWarehouseById(
        [Description("Warehouse id.")] Guid id, GetWarehouseByIdQueryHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new GetWarehouseByIdQuery(id), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Results<Created<WarehouseDto>, ProblemHttpResult>> CreateWarehouse(
        WarehouseRequest request, CreateWarehouseCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new CreateWarehouseCommand(request.Code, request.Name, request.Location), cancellationToken);
        return result.IsSuccess ? TypedResults.Created($"/warehouses/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<Results<Ok<WarehouseDto>, ProblemHttpResult>> UpdateWarehouse(
        [Description("Warehouse id.")] Guid id, WarehouseRequest request, UpdateWarehouseCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new UpdateWarehouseCommand(id, request.Code, request.Name, request.Location, request.Version), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Ok<RepublishWarehousesResponse>> RepublishWarehouses(
        RepublishWarehousesCommandHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(new RepublishWarehousesResponse(await handler.Handle(new RepublishWarehousesCommand(), cancellationToken)));

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteWarehouse(
        [Description("Warehouse id.")] Guid id, DeleteWarehouseCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new DeleteWarehouseCommand(id), cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem();
    }
}
