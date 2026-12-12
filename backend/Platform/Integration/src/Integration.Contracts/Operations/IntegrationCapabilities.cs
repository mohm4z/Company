namespace Integration.Contracts.Operations;

/// <summary>Vendor-neutral capability ids (docs/plans/INTEGRATION-PLAN.md D4, §3). Lower case, stable.</summary>
public static class IntegrationCapabilities
{
    public const string PartyVerification = "party-verification";
    public const string Crm = "crm";

    public static IReadOnlyList<string> All { get; } = [PartyVerification, Crm];
}
