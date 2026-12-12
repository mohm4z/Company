namespace BB.Security.ServiceTokens;

/// <summary>
/// Settings of the "ServiceClient" section: this deployable's machine client at the Identity service, used to get
/// service tokens for calls to other services (docs/plans/INTEGRATION-PLAN.md §5.1). The secret comes from a Kubernetes Secret
/// (<c>ServiceClient__ClientSecret</c>); development values live in appsettings.Development.json.
/// </summary>
public sealed class ServiceClientOptions
{
    public const string SectionName = "ServiceClient";

    /// <summary>The deployable's machine client id, e.g. <c>sales-api</c>. Required.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Required.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// The token endpoint. Empty: <c>{Authentication:Authority}connect/token</c>, the Identity service every service
    /// already trusts.
    /// </summary>
    public string TokenEndpoint { get; set; } = string.Empty;

    /// <summary>A token is renewed when this share of its lifetime has passed (0.8: at 4 of 5 minutes).</summary>
    public double RenewAt { get; set; } = 0.8;

    /// <summary>Timeout of one token request.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>After a failed renewal, the still-valid token is used and no new request is made for this long.</summary>
    public TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromSeconds(5);
}
