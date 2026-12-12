namespace Platform.Integration.Client;

/// <summary>
/// Section <c>Integration:Client</c> of a calling service (docs/plans/INTEGRATION-PLAN.md §7 "Client side defaults"): per
/// capability timeouts, e.g. <c>Integration:Client:Timeouts:party-verification = 00:00:05</c>. A capability without one
/// uses <c>Grpc:Clients:integration:Timeout</c> (10 s by default for Integration). The transport settings (address
/// <c>dns:///integration-api-grpc.&lt;namespace&gt;.svc.cluster.local:8081</c>, retries, circuit breaker) are
/// <c>Grpc:Clients:integration</c> (BB.Grpc).
/// </summary>
public sealed class IntegrationClientOptions
{
    public const string SectionName = "Integration:Client";

    public Dictionary<string, TimeSpan> Timeouts { get; set; } = new(StringComparer.Ordinal);

    public TimeSpan? TimeoutFor(string capabilityId) => Timeouts.TryGetValue(capabilityId, out var timeout) ? timeout : null;

    /// <summary>
    /// This service's machine client id, named as the caller of async requests (Integration checks it against
    /// <c>Integration:Callers</c> and sends the result to that service's results topic). Default: <c>ServiceClient:ClientId</c>.
    /// </summary>
    public string? Caller { get; set; }

    /// <summary>Where async requests go. Tests may use their own topic; production keeps the default.</summary>
    /// <summary>
    /// Topic of a capability's inbound partner events (<c>{0}</c> = capability id); read by
    /// <c>AddIntegrationInboundHandler</c>. Tests use topics of their own.
    /// </summary>
    public string InboundTopicFormat { get; set; } = "integration.inbound.{0}.v1";

    public string RequestsTopic { get; set; } = global::Integration.Contracts.Topics.Requests;

    /// <summary>
    /// The results topic this service reads (<c>AddIntegrationResults</c>). Default:
    /// <c>integration.results.&lt;service&gt;.v1</c> for <see cref="Caller"/>.
    /// </summary>
    public string? ResultsTopic { get; set; }
}
