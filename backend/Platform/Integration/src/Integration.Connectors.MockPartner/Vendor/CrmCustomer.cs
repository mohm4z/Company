namespace Integration.Connectors.MockPartner.Vendor;

/// <summary>The mock partner's <c>PUT /crm/customers/{externalRef}</c> body (its own API, not our contract).</summary>
internal sealed record CrmCustomerRequest(string Name, string Email, string? TaxNumber, string? LegalName);

/// <summary>The mock CRM's answer.</summary>
internal sealed record CrmCustomerResponse(string CrmCustomerId);
