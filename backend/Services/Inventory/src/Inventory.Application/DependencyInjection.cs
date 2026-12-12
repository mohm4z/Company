using Inventory.Application.Features.Maintenance.Commands.PurgeMessages;
using Inventory.Application.Features.Warehouses.Commands.CreateWarehouse;
using Inventory.Application.Features.Warehouses.Commands.DeleteWarehouse;
using Inventory.Application.Features.Warehouses.Commands.RepublishWarehouses;
using Inventory.Application.Features.Warehouses.Commands.UpdateWarehouse;
using Inventory.Application.Features.Warehouses.Queries.GetWarehouseById;
using Inventory.Application.Features.Warehouses.Queries.ListWarehouses;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Application;

/// <summary>Registers the Inventory use-case handlers.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInventoryApplication(this IServiceCollection services)
    {
        services.AddScoped<ListWarehousesQueryHandler>();
        services.AddScoped<GetWarehouseByIdQueryHandler>();
        services.AddScoped<CreateWarehouseCommandHandler>();
        services.AddScoped<UpdateWarehouseCommandHandler>();
        services.AddScoped<DeleteWarehouseCommandHandler>();
        services.AddScoped<RepublishWarehousesCommandHandler>();

        // Housekeeping, run by Inventory.Worker's jobs (docs/plans/BACKGROUND-JOBS-PLAN.md D17, J8).
        services.AddScoped<PurgeMessagesCommandHandler>();
        return services;
    }
}
