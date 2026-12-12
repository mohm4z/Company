namespace Sales.Application.Features.Customers.Commands.UpdateCustomer;

/// <summary>Command: change a customer's name, email, phone, default warehouse and tax number.</summary>
/// <param name="Version">The version the client read (round-2 B-01); a stale one answers 409.</param>
/// <param name="TaxNumber">The tax number to keep (unchanged: no registry check), set, change (checked) or remove (null).</param>
public sealed record UpdateCustomerCommand(
    Guid Id, string? Name, string? Email, string? Phone, Guid? DefaultWarehouseId = null, long? Version = null, string? TaxNumber = null);
