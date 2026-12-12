namespace BB.Security;

/// <summary>Settings of the "Authentication" configuration section: how a service trusts our own access tokens.</summary>
public sealed class PlatformAuthenticationOptions
{
    public const string SectionName = "Authentication";

    /// <summary>
    /// The Identity service's issuer URL (<c>Identity:Issuer</c>), e.g. <c>http://localhost:5061/</c>. Discovery and the
    /// signing keys (JWKS) are read from it once and cached: tokens are then validated offline. Required.
    /// </summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>Audience every access token must carry (<c>aud</c>).</summary>
    public string Audience { get; set; } = "company-api";

    /// <summary>
    /// The audience of <b>service tokens</b> this service accepts on its internal gRPC services: its own short name, e.g.
    /// <c>sales</c> (docs/plans/INTEGRATION-PLAN.md §5.1). Empty: the service accepts no service token.
    /// </summary>
    public string ServiceAudience { get; set; } = string.Empty;

    /// <summary>Refuse a plain-HTTP authority. Off only for local development.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Tolerance for clock differences when checking <c>exp</c>/<c>nbf</c>.</summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(30);
}
