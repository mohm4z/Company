using BB.Domain;

namespace Integration.Domain.Partners;

/// <summary>Errors and limits of partners and their keys (docs/plans/INTEGRATION-PLAN.md §9).</summary>
public static class PartnerErrors
{
    public const int NameMaxLength = 200;
    public const int MaxListEntries = 50;
    public const int DefaultRateLimitPerMinute = 600;
    public const int MaxRateLimitPerMinute = 100_000;

    /// <summary>Two active keys per partner: the current one and the next one during a rotation.</summary>
    public const int MaxActiveKeys = 2;

    public const string TooManyActiveKeysCode = "PartnerKey.TooManyActive";

    public static readonly Error IdInvalid = Error.Validation(
        "Partner.Id.Invalid", "The partner id must be lower case letters, digits, hyphens and dots, start with a letter, at most 100 characters.", "id");

    public static readonly Error NameRequired = Error.Validation("Partner.Name.Required", "The name is required.", "name");

    public static readonly Error NameTooLong = Error.Validation("Partner.Name.TooLong", $"The name must be at most {NameMaxLength} characters.", "name");

    public static readonly Error RateLimitInvalid = Error.Validation(
        "Partner.RateLimit.Invalid", $"The rate limit must be 1 to {MaxRateLimitPerMinute} requests per minute.", "rateLimitPerMinute");

    public static readonly Error TooManyAddresses = Error.Validation(
        "Partner.IpAllowList.TooLong", $"At most {MaxListEntries} addresses or ranges.", "ipAllowList");

    public static readonly Error ExpiryInPast = Error.Validation("PartnerKey.ExpiresAt.Past", "The expiry must be in the future.", "expiresAtUtc");

    public static Error NotFound(string id) => Error.NotFound("Partner.NotFound", $"Partner '{id}' was not found.");

    public static Error KeyNotFound(string keyId) => Error.NotFound("PartnerKey.NotFound", $"Key '{keyId}' of this partner was not found.");

    public static Error AddressInvalid(string value) => Error.Validation(
        "Partner.IpAllowList.Invalid", $"'{value}' is not an IP address or a CIDR range (e.g. 203.0.113.0/24).", "ipAllowList");

    public static Error ConnectorUnknown(string connectorId) => Error.Validation(
        "Partner.Connector.Unknown", $"Connector '{connectorId}' is not part of this build.", "connectorId");

    public static Error ConnectorChanged(string connectorId) => Error.Validation(
        "Partner.Connector.Fixed", $"A partner's connector cannot change (it is '{connectorId}'); create another partner.", "connectorId");

    public static Error EventUnknown(string connectorId, string eventType) => Error.Validation(
        "Partner.AllowedEvents.Unknown", $"Connector '{connectorId}' accepts no inbound event '{eventType}'.", "allowedEvents");

    public static Error QueryUnknown(string connectorId, string query) => Error.Validation(
        "Partner.AllowedQueries.Unknown", $"Connector '{connectorId}' answers no inbound query '{query}'.", "allowedQueries");

    public static readonly Error TooManyActiveKeys = Error.Conflict(
        TooManyActiveKeysCode, $"The partner already has {MaxActiveKeys} active keys; revoke one first.");

    public static Error KeyAlreadyRevoked(string keyId) => Error.Conflict("PartnerKey.Revoked", $"Key '{keyId}' is already revoked.");
}
