using BB.Domain;
using Integration.Domain.Errors;
using Integration.Domain.Shared;

namespace Integration.Domain.Partners;

/// <summary>
/// Errors and limits of partners and their keys (docs/plans/INTEGRATION-PLAN.md §9), built from the Integration catalog
/// (<see cref="IntegrationErrorCodes"/>). Messages name no ids or values (Constitution 5.4).
/// </summary>
public static class PartnerErrors
{
    public const int NameMaxLength = 200;
    public const int MaxListEntries = 50;
    public const int DefaultRateLimitPerMinute = 600;
    public const int MaxRateLimitPerMinute = 100_000;

    /// <summary>Two active keys per partner: the current one and the next one during a rotation.</summary>
    public const int MaxActiveKeys = 2;

    public static readonly Error IdInvalid = IntegrationErrorCodes.Partner.Id.Invalid.ToError(("max", Ids.MaxLength));

    public static readonly Error NameRequired = IntegrationErrorCodes.Partner.Name.Required.ToError();

    public static readonly Error NameTooLong = IntegrationErrorCodes.Partner.Name.TooLong.ToError(("max", NameMaxLength));

    public static readonly Error RateLimitInvalid = IntegrationErrorCodes.Partner.RateLimit.Invalid.ToError(("max", MaxRateLimitPerMinute));

    public static readonly Error TooManyAddresses = IntegrationErrorCodes.Partner.IpAllowList.TooLong.ToError(("max", MaxListEntries));

    public static readonly Error ExpiryInPast = IntegrationErrorCodes.PartnerKey.ExpiresAt.Past.ToError();

    public static readonly Error TooManyActiveKeys = IntegrationErrorCodes.PartnerKey.TooManyActive.ToError(("max", MaxActiveKeys));

    public static Error NotFound(string id) => IntegrationErrorCodes.Partner.NotFound.ToError();

    public static Error KeyNotFound(string keyId) => IntegrationErrorCodes.PartnerKey.NotFound.ToError();

    public static Error AddressInvalid(string value) => IntegrationErrorCodes.Partner.IpAllowList.Invalid.ToError();

    public static Error ConnectorUnknown(string connectorId) => IntegrationErrorCodes.Partner.Connector.Unknown.ToError();

    public static Error ConnectorChanged(string connectorId) => IntegrationErrorCodes.Partner.Connector.Fixed.ToError();

    public static Error EventUnknown(string connectorId, string eventType) =>
        IntegrationErrorCodes.Partner.AllowedEvents.Unknown.ToError() with { Message = $"The connector accepts no inbound event '{eventType}'." };

    public static Error QueryUnknown(string connectorId, string query) =>
        IntegrationErrorCodes.Partner.AllowedQueries.Unknown.ToError() with { Message = $"The connector answers no inbound query '{query}'." };

    public static Error KeyAlreadyRevoked(string keyId) => IntegrationErrorCodes.PartnerKey.Revoked.ToError();
}
