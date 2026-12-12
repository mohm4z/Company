namespace Integration.Application.Abstractions;

/// <summary>Host-level switches of the use cases.</summary>
public sealed class IntegrationApplicationOptions
{
    /// <summary>
    /// Settings URLs must point to the connector's allowed hosts (docs/plans/INTEGRATION-PLAN.md §14). True outside
    /// Development; set by the host from its environment.
    /// </summary>
    public bool EnforceAllowedHosts { get; set; } = true;
}
