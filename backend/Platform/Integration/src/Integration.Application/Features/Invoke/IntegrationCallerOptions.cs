namespace Integration.Application.Features.Invoke;

/// <summary>
/// Who may use which capability (docs/plans/INTEGRATION-PLAN.md §5.1), section <c>Integration:Callers</c>, per environment:
/// <code>
/// "Integration": { "Callers": { "sales-api": { "Capabilities": [ "party-verification", "crm" ] } } }
/// </code>
/// The key is the machine client id of the service token. A call outside the list is <c>Forbidden</c>
/// (<c>PERMISSION_DENIED</c>) and logged.
/// </summary>
public sealed class IntegrationCallerOptions
{
    public const string SectionName = "Integration:Callers";

    public Dictionary<string, CallerEntry> Callers { get; set; } = new(StringComparer.Ordinal);

    public bool IsAllowed(string caller, string capabilityId) =>
        Callers.TryGetValue(caller, out var entry) && entry.Capabilities.Contains(capabilityId, StringComparer.Ordinal);

    public sealed class CallerEntry
    {
        public List<string> Capabilities { get; set; } = [];
    }
}
