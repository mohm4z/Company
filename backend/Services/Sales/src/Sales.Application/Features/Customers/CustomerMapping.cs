using Sales.Domain.Customers;
using Sales.Domain.Warehouses;

namespace Sales.Application.Features.Customers;

/// <summary>Customer → <see cref="CustomerDto"/>; also used by the read store in Infrastructure.</summary>
public static class CustomerMapping
{
    /// <param name="defaultWarehouse">The customer's default warehouse, already loaded (null when none is set).</param>
    public static CustomerDto ToDto(this Customer customer, Warehouse? defaultWarehouse) =>
        new(
            customer.Id.Value,
            customer.Name,
            customer.Email.Value,
            customer.Phone,
            customer.DefaultWarehouseId?.Value,
            defaultWarehouse is null ? null : DisplayName(defaultWarehouse.Code, defaultWarehouse.Name),
            defaultWarehouse?.IsActive,
            customer.CreatedAtUtc,
            customer.UpdatedAtUtc,
            customer.TaxNumber,
            customer.TaxNumberStatus?.ToString(),
            customer.VerifiedLegalName,
            customer.TaxNumberVerifiedAtUtc,
            customer.CrmCustomerId,
            customer.Version);

    public static string DisplayName(string code, string name) => $"{code} - {name}";
}
