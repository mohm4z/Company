using System.ComponentModel.DataAnnotations;
using Integration.Domain.Partners;

namespace Integration.Application.Features.Partners;

/// <summary>A partner as the management API shows it. Keys show ids and dates only, never a secret.</summary>
public sealed record PartnerDto(
    string Id,
    string Name,
    string ConnectorId,
    bool Enabled,
    IReadOnlyList<string> AllowedEvents,
    IReadOnlyList<string> AllowedQueries,
    IReadOnlyList<string> IpAllowList,
    int RateLimitPerMinute,
    long Version,
    DateTime CreatedAtUtc,
    DateTime ChangedAtUtc,
    string ChangedBy,
    IReadOnlyList<PartnerKeyDto> Keys)
{
    public static PartnerDto From(Partner partner, IEnumerable<PartnerKey> keys, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(partner);
        return new PartnerDto(
            partner.Id, partner.Name, partner.ConnectorId, partner.Enabled, partner.AllowedEvents, partner.AllowedQueries, partner.IpAllowList,
            partner.RateLimitPerMinute, partner.Version, partner.CreatedAtUtc, partner.ChangedAtUtc, partner.ChangedBy,
            [.. keys.OrderByDescending(k => k.CreatedAtUtc).Select(k => PartnerKeyDto.From(k, nowUtc))]);
    }

    /// <summary>What the caller may do: <c>enable</c> / <c>disable</c>, <c>edit</c>, <c>createKey</c> (while fewer than two keys are active).</summary>
    [Required]
    public IReadOnlyList<string> Actions { get; init; } = [];
}

/// <summary>A key without its secret.</summary>
public sealed record PartnerKeyDto(string KeyId, DateTime CreatedAtUtc, DateTime? ExpiresAtUtc, DateTime? RevokedAtUtc, bool Active)
{
    public static PartnerKeyDto From(PartnerKey key, DateTime nowUtc) =>
        new(key.KeyId, key.CreatedAtUtc, key.ExpiresAtUtc, key.RevokedAtUtc, key.IsActive(nowUtc));

    /// <summary>What the caller may do: <c>revoke</c> (a key not revoked yet, with Integration.Secrets.Manage).</summary>
    [Required]
    public IReadOnlyList<string> Actions { get; init; } = [];
}

/// <summary>
/// A new key with its secret: the only time the secret is shown (docs/plans/INTEGRATION-PLAN.md §9). Give it to the partner
/// over a safe channel; it signs every request (HMAC-SHA256).
/// </summary>
public sealed record CreatedPartnerKeyDto(string KeyId, string PartnerId, string Secret, DateTime CreatedAtUtc, DateTime? ExpiresAtUtc)
{
    /// <summary>Never prints the secret.</summary>
    public override string ToString() => $"CreatedPartnerKeyDto {{ KeyId = {KeyId}, PartnerId = {PartnerId} }}";
}
