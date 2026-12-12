using Microsoft.Extensions.DependencyInjection;
using Sales.Application.Features.Customers.Commands.CreateCustomer;
using Sales.Application.Features.Customers.Commands.DeleteCustomer;
using Sales.Application.Features.Customers.Commands.UpdateCustomer;
using Sales.Application.Features.Customers.Queries.GetCustomerById;
using Sales.Application.Features.Customers.Queries.GetTaxNumberStatus;
using Sales.Application.Features.Customers.Queries.ListCustomers;
using Sales.Application.Features.Maintenance.Commands.PurgeMessages;
using Sales.Application.Features.Warehouses.Queries.ListWarehouses;
using Sales.Application.IntegrationEventHandlers.Inventory;

namespace Sales.Application;

/// <summary>Registers the Sales use-case handlers.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddSalesApplication(this IServiceCollection services)
    {
        services.AddScoped<ListCustomersQueryHandler>();
        services.AddScoped<GetCustomerByIdQueryHandler>();
        services.AddScoped<GetTaxNumberStatusQueryHandler>();
        services.AddScoped<CreateCustomerCommandHandler>();
        services.AddScoped<UpdateCustomerCommandHandler>();
        services.AddScoped<DeleteCustomerCommandHandler>();
        services.AddScoped<ListWarehousesQueryHandler>();

        // Housekeeping, run by Sales.Worker's jobs (docs/plans/BACKGROUND-JOBS-PLAN.md D17).
        services.AddScoped<PurgeMessagesCommandHandler>();

        // Integration events from other services (called by the Kafka consumers in Infrastructure).
        services.AddScoped<WarehouseEventsHandler>();
        return services;
    }
}
