namespace Integration.Application.Features.Configuration;

/// <summary>Cache tags of partners and their keys (the Gateway reads both through the cache, docs/plans/INTEGRATION-PLAN.md §10).</summary>
public static class PartnerCache
{
    public static string PartnerTag(string partnerId) => $"integration:partners:{partnerId}";

    /// <summary>Every key lookup (keys are found by key id, before the partner is known): dropped on any key change.</summary>
    public const string KeysTag = "integration:partner-keys";
}
