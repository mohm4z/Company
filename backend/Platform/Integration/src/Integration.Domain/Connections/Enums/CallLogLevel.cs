namespace Integration.Domain.Connections.Enums;

/// <summary>What the calls log keeps of a connection's payloads (docs/plans/INTEGRATION-PLAN.md D19).</summary>
public enum CallLogLevel
{
    /// <summary>No calls-log rows for this connection (metrics and logs still count it).</summary>
    None = 0,

    /// <summary>Metadata only: outcome, duration, ids; no bodies.</summary>
    Metadata = 1,

    /// <summary>Metadata plus masked, capped (16 KB) request and response bodies.</summary>
    Masked = 2,
}
