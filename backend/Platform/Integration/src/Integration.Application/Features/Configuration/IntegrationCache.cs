namespace Integration.Application.Features.Configuration;

/// <summary>
/// Cache tags of the runtime configuration (docs/plans/INTEGRATION-PLAN.md §10 "Config cache"). Command handlers invalidate
/// them after their commit; every pod drops its copy through the Redis backplane, so a change reaches every pod within
/// about a second (bounded by the 30 s entry lifetime when Redis is down).
/// </summary>
public static class IntegrationCache
{
    /// <summary>A connection: its settings, policies, enabled flag and (L1 only) its decrypted secrets.</summary>
    public static string ConnectionTag(string connectionId) => $"integration:connections:{connectionId}";

    /// <summary>Every binding.</summary>
    public const string BindingsTag = "integration:bindings";
}
