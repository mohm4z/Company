namespace Integration.Infrastructure.Inbound;

/// <summary><c>Integration:Gateway</c>: limits of the partner endpoints, webhooks and queries (docs/plans/INTEGRATION-PLAN.md §9, §14).</summary>
public sealed class GatewayOptions
{
    public const string SectionName = "Integration:Gateway";

    /// <summary>Largest webhook body (413 above it). Default 256 KB, as INT_INBOUND_MESSAGES keeps.</summary>
    public int MaxBodyBytes { get; set; } = Domain.InboundMessages.InboundMessage.MaxBodyBytes;

    /// <summary>How far <c>X-Partner-Timestamp</c> may be from this pod's clock, either way. Default 5 minutes.</summary>
    public TimeSpan TimestampTolerance { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The whole budget of a partner query (§9 "Query"), also the deadline of the internal gRPC call it makes: past it
    /// the partner gets 503. Default 5 s.
    /// </summary>
    public TimeSpan QueryTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Longest path and query string of a partner query (414 above it). Default 2048 characters.</summary>
    public int MaxQueryLength { get; set; } = 2048;
}
