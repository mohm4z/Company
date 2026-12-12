namespace Integration.Infrastructure.Inbound;

/// <summary><c>Integration:Inbound</c>: the worker's inbound pump (docs/plans/INTEGRATION-PLAN.md §9 step 5).</summary>
public sealed class IntegrationInboundOptions
{
    public const string SectionName = "Integration:Inbound";

    /// <summary>The topic of a capability's internal events; <c>{0}</c> is the capability id (tests use topics of their own).</summary>
    public string TopicFormat { get; set; } = "integration.inbound.{0}.v1";

    /// <summary>How often the pump looks for received messages (the Gateway is another process: it cannot wake the pump).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Messages taken per pass (one transaction).</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>The longest a connector may take to map one message.</summary>
    public TimeSpan MapTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public string TopicFor(string capabilityId) => string.Format(System.Globalization.CultureInfo.InvariantCulture, TopicFormat, capabilityId);
}
