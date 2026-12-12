namespace Integration.Connectors.MockPartner.Vendor;

/// <summary>The mock partner's <c>POST /registry/verify</c> body (its own API, not our contract).</summary>
internal sealed record RegistryVerifyRequest(string TaxNumber, string? CountryCode);

/// <summary>The mock partner's answer.</summary>
internal sealed record RegistryVerifyResponse(bool IsValid, string? LegalName, string? Status);
