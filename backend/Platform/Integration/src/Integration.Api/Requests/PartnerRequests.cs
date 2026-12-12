using System.ComponentModel;

namespace Integration.Api.Requests;

/// <summary>A partner: who may send which webhooks and queries (docs/plans/INTEGRATION-PLAN.md §9).</summary>
public sealed record PutPartnerRequest(
    [property: Description("The connector that maps this partner's traffic, e.g. mockpartner. Fixed once the partner exists.")] string? ConnectorId,
    [property: Description("Display name, at most 200 characters.")] string? Name,
    [property: Description("Webhook event types the partner may send; each must be an inbound event of the connector.")] IReadOnlyList<string>? AllowedEvents,
    [property: Description("Query names the partner may call (phase I6); each must be an inbound query of the connector.")] IReadOnlyList<string>? AllowedQueries,
    [property: Description("Addresses or CIDR ranges the partner calls from; empty: any address.")] IReadOnlyList<string>? IpAllowList,
    [property: Description("Requests per minute per Gateway pod, 1-100000. Default 600.")] int? RateLimitPerMinute);

/// <summary>A new partner key.</summary>
public sealed record CreatePartnerKeyRequest(
    [property: Description("When the key stops working (UTC); omit for no expiry.")] DateTime? ExpiresAtUtc);
