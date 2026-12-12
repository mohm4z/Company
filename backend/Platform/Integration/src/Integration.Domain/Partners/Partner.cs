using System.Net;
using BB.Domain;
using Integration.Domain.Shared;

namespace Integration.Domain.Partners;

/// <summary>
/// An external system that calls us through Integration.Gateway (docs/plans/INTEGRATION-PLAN.md §9 <c>INT_PARTNERS</c>), bound to
/// a connector whose inbound handlers map its messages. Phase I2 creates the table; management and use come with I5.
/// </summary>
public sealed class Partner : AggregateRoot<string>, IVersioned
{
    private Partner(string id, string name, string connectorId, DateTime nowUtc, string changedBy)
        : base(id)
    {
        Name = name;
        ConnectorId = connectorId;
        AllowedEvents = [];
        AllowedQueries = [];
        IpAllowList = [];
        CreatedAtUtc = nowUtc;
        ChangedAtUtc = nowUtc;
        ChangedBy = changedBy;
    }

    public string Name { get; private set; }

    public string ConnectorId { get; private init; }

    public bool Enabled { get; private set; }

    public List<string> AllowedEvents { get; private set; }

    public List<string> AllowedQueries { get; private set; }

    /// <summary>CIDR ranges; empty: any address.</summary>
    public List<string> IpAllowList { get; private set; }

    /// <summary>Requests per minute per Gateway pod; 0: the Gateway's default.</summary>
    public int RateLimitPerMinute { get; private set; }

    public long Version { get; private set; } = 1;

    public DateTime CreatedAtUtc { get; private init; }

    public DateTime ChangedAtUtc { get; private set; }

    public string ChangedBy { get; private set; }

    /// <summary>A new partner starts disabled, with nothing allowed.</summary>
    public static Partner Create(string id, string name, string connectorId, DateTime nowUtc, string changedBy) =>
        new(id, name, connectorId, nowUtc, changedBy) { RateLimitPerMinute = PartnerErrors.DefaultRateLimitPerMinute };

    /// <summary>
    /// A new partner (disabled until enabled) with what <see cref="Update"/> checks. The caller checked that the connector
    /// exists and declares every allowed event and query.
    /// </summary>
    public static Result<Partner> Create(
        string id, string connectorId, string? name, IReadOnlyCollection<string> allowedEvents, IReadOnlyCollection<string> allowedQueries,
        IReadOnlyCollection<string> ipAllowList, int rateLimitPerMinute, DateTime nowUtc, string changedBy)
    {
        if (!Ids.IsValid(id))
        {
            return Result.Failure<Partner>(PartnerErrors.IdInvalid);
        }

        var partner = new Partner(id, name?.Trim() ?? string.Empty, connectorId, nowUtc, changedBy);
        var applied = partner.Apply(name, allowedEvents, allowedQueries, ipAllowList, rateLimitPerMinute);
        return applied.IsFailure ? Result.Failure<Partner>([.. applied.Errors]) : partner;
    }

    /// <summary>Replaces name, allowed events and queries, IP allow-list and rate limit (PUT). The version goes up.</summary>
    public Result Update(
        string? name, IReadOnlyCollection<string> allowedEvents, IReadOnlyCollection<string> allowedQueries, IReadOnlyCollection<string> ipAllowList,
        int rateLimitPerMinute, DateTime nowUtc, string changedBy)
    {
        var applied = Apply(name, allowedEvents, allowedQueries, ipAllowList, rateLimitPerMinute);
        if (applied.IsFailure)
        {
            return applied;
        }

        Touch(nowUtc, changedBy);
        return Result.Success();
    }

    /// <summary>Turns inbound traffic of the partner on or off. False when it already was (nothing changes).</summary>
    public bool SetEnabled(bool enabled, DateTime nowUtc, string changedBy)
    {
        if (Enabled == enabled)
        {
            return false;
        }

        Enabled = enabled;
        Touch(nowUtc, changedBy);
        return true;
    }

    /// <summary>A key of the partner was created or revoked: the partner counts as changed (new ETag).</summary>
    public void KeysChanged(DateTime nowUtc, string changedBy) => Touch(nowUtc, changedBy);

    /// <summary>True when <paramref name="address"/> may call: no allow-list, or an entry (address or CIDR range) contains it.</summary>
    public static bool IsAddressAllowed(IReadOnlyCollection<string> ipAllowList, IPAddress? address)
    {
        ArgumentNullException.ThrowIfNull(ipAllowList);
        if (ipAllowList.Count == 0)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        foreach (var entry in ipAllowList)
        {
            if (IPNetwork.TryParse(entry, out var network) && network.Contains(address))
            {
                return true;
            }

            if (IPAddress.TryParse(entry, out var single) && single.Equals(address))
            {
                return true;
            }
        }

        return false;
    }

    private Result Apply(
        string? name, IReadOnlyCollection<string> allowedEvents, IReadOnlyCollection<string> allowedQueries, IReadOnlyCollection<string> ipAllowList,
        int rateLimitPerMinute)
    {
        ArgumentNullException.ThrowIfNull(allowedEvents);
        ArgumentNullException.ThrowIfNull(allowedQueries);
        ArgumentNullException.ThrowIfNull(ipAllowList);
        var errors = new List<Error>();
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            errors.Add(PartnerErrors.NameRequired);
        }
        else if (trimmed.Length > PartnerErrors.NameMaxLength)
        {
            errors.Add(PartnerErrors.NameTooLong);
        }

        if (rateLimitPerMinute is < 1 or > PartnerErrors.MaxRateLimitPerMinute)
        {
            errors.Add(PartnerErrors.RateLimitInvalid);
        }

        var addresses = ipAllowList.Select(a => a.Trim()).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (addresses.Count > PartnerErrors.MaxListEntries)
        {
            errors.Add(PartnerErrors.TooManyAddresses);
        }

        foreach (var address in addresses)
        {
            if (!IPNetwork.TryParse(address, out _) && !IPAddress.TryParse(address, out _))
            {
                errors.Add(PartnerErrors.AddressInvalid(address));
            }
        }

        if (errors.Count > 0)
        {
            return Result.Failure([.. errors]);
        }

        Name = trimmed;
        AllowedEvents = [.. allowedEvents.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        AllowedQueries = [.. allowedQueries.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        IpAllowList = addresses;
        RateLimitPerMinute = rateLimitPerMinute;
        return Result.Success();
    }

    private void Touch(DateTime nowUtc, string changedBy)
    {
        ChangedAtUtc = nowUtc;
        ChangedBy = changedBy;
        Version++;
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private Partner()
        : base(default!)
    {
    }
#pragma warning restore CS8618
}
