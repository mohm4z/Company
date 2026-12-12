namespace Sales.Application.Features.Customers.Commands.CreateCustomer;

/// <summary>Command: register a new customer, optionally with a default warehouse and a tax number (checked with the registry).</summary>
public sealed record CreateCustomerCommand(string? Name, string? Email, string? Phone, Guid? DefaultWarehouseId = null, string? TaxNumber = null);
