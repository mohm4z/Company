using Integration.Contracts.Operations;

namespace Integration.Connectors.Abstractions;

/// <summary>
/// What a connector is and what it does (docs/plans/INTEGRATION-PLAN.md §6), read by the connector registry at start and
/// shown by <c>GET /integration/connectors</c>. Ids are stable: connections and bindings in the database point to them.
/// </summary>
public sealed record ConnectorDescriptor
{
    /// <summary>Stable id, lower case letters, digits and hyphens (<c>mockpartner</c>).</summary>
    public required string Id { get; init; }

    public required string NameEn { get; init; }

    public required string NameAr { get; init; }

    public required string Vendor { get; init; }

    /// <summary>Version of the connector code (not of the vendor API), shown in the dashboard.</summary>
    public required string Version { get; init; }

    /// <summary>
    /// Ids of the contract operations it implements (<see cref="IntegrationOperations"/>); each must exist in the
    /// contract, and the mode comes from there.
    /// </summary>
    public required IReadOnlyList<string> Operations { get; init; }

    /// <summary>
    /// The settings record (non-secret values such as <c>BaseUrl</c>). Its JSON Schema, made by
    /// <see cref="Settings.SettingsSchema"/>, drives the dashboard form and validates every change.
    /// </summary>
    public required Type SettingsType { get; init; }

    /// <summary>Names of the secrets the connection needs (<c>ApiKey</c>, <c>ClientSecret</c>). Write-only.</summary>
    public IReadOnlyList<string> SecretNames { get; init; } = [];

    /// <summary>Webhook types a partner of this connector may send (<c>party-verification.revoked</c>).</summary>
    public IReadOnlyList<string> InboundEvents { get; init; } = [];

    /// <summary>Queries a partner of this connector may make (<c>customer-status</c>).</summary>
    public IReadOnlyList<string> InboundQueries { get; init; } = [];

    /// <summary>
    /// Header names and JSON property paths masked in logs and the calls log, besides every secret value
    /// (docs/plans/INTEGRATION-PLAN.md §14).
    /// </summary>
    public IReadOnlyList<string> SensitiveFields { get; init; } = [];

    /// <summary>
    /// Hosts the settings' URLs may point to outside Development (<c>api.vendor.example</c>, <c>*.vendor.example</c>),
    /// so a settings change cannot turn the connector into an SSRF tool (§14). Empty: no URL setting is allowed outside
    /// Development.
    /// </summary>
    public IReadOnlyList<string> AllowedHosts { get; init; } = [];

    /// <summary>The contract entries of <see cref="Operations"/> (unknown ids are left out; the registry reports them).</summary>
    public IEnumerable<OperationInfo> OperationInfos() =>
        Operations.Select(IntegrationOperations.Find).OfType<OperationInfo>();

    /// <summary>The capabilities this connector serves (from its operations).</summary>
    public IEnumerable<string> Capabilities() => OperationInfos().Select(o => o.CapabilityId).Distinct(StringComparer.Ordinal);
}
