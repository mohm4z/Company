namespace Integration.Contracts;

/// <summary>
/// Kafka topics of the Integration service (docs/plans/INTEGRATION-PLAN.md D11, D14, §17): async requests and their results
/// (phase I4), inbound events (I5). Every topic is listed in deploy/kafka with its ACLs.
/// </summary>
public static class Topics
{
    /// <summary>Async requests of every caller, written through the caller's outbox; consumed by Integration.Worker. Key = the ordering key.</summary>
    public const string Requests = "integration.requests.v1";

    /// <summary>Results of async requests for Sales (<see cref="ResultsFor"/> of <c>sales</c>).</summary>
    public const string SalesResults = "integration.results.sales.v1";

    /// <summary>Results of async requests for one caller service (only that service may read it).</summary>
    public static string ResultsFor(string service) => $"integration.results.{service}.v1";

    /// <summary>
    /// The service name of a machine client, for its results topic: the client id without a trailing <c>-api</c> or
    /// <c>-worker</c> (<c>sales-api</c> → <c>sales</c>).
    /// </summary>
    public static string ServiceOf(string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        foreach (var suffix in (ReadOnlySpan<string>)["-api", "-worker"])
        {
            if (clientId.EndsWith(suffix, StringComparison.Ordinal) && clientId.Length > suffix.Length)
            {
                return clientId[..^suffix.Length];
            }
        }

        return clientId;
    }

    /// <summary>Inbound events of capability <c>party-verification</c> (<c>PartyVerificationRevoked</c>), read by Sales.</summary>
    public const string PartyVerificationInbound = "integration.inbound.party-verification.v1";

    /// <summary>Partner webhooks of one capability, mapped to internal events.</summary>
    public static string InboundFor(string capabilityId) => $"integration.inbound.{capabilityId}.v1";
}
