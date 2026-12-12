namespace Sales.Application.Features.Customers;

/// <summary>Read model of a customer, as returned by the API.</summary>
/// <param name="DefaultWarehouseId">Optional default warehouse (Sales' copy of an Inventory warehouse).</param>
/// <param name="DefaultWarehouseName">"CODE - Name" of that warehouse, or null when none is set.</param>
/// <param name="DefaultWarehouseActive">False when Inventory has since deleted that warehouse; null when none is set.</param>
/// <param name="TaxNumber">Optional tax number (upper case).</param>
/// <param name="TaxNumberStatus">Unverified, Verified or Revoked; null when there is no tax number.</param>
/// <param name="VerifiedLegalName">The registry's legal name, when it verified the tax number.</param>
/// <param name="TaxNumberVerifiedAtUtc">When the registry verified it.</param>
/// <param name="CrmCustomerId">The partner CRM's id, once a verified customer was upserted there (asynchronously).</param>
/// <param name="Version">Send it back with an update (round-2 B-01, optimistic concurrency).</param>
public sealed record CustomerDto(
    Guid Id,
    string Name,
    string Email,
    string Phone,
    Guid? DefaultWarehouseId,
    string? DefaultWarehouseName,
    bool? DefaultWarehouseActive,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    string? TaxNumber,
    string? TaxNumberStatus,
    string? VerifiedLegalName,
    DateTime? TaxNumberVerifiedAtUtc,
    string? CrmCustomerId,
    long Version);
