namespace MockPartner;

/// <summary>Section <c>MockPartner</c>.</summary>
internal sealed class MockPartnerOptions
{
    public const string SectionName = "MockPartner";

    /// <summary>The key callers send in <c>X-Api-Key</c> (a throwaway development value).</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>How long "slow" answers take (test numbers ending 999, mode <c>slow</c>).</summary>
    public TimeSpan SlowDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Where and how <c>/admin/send-webhook</c> and <c>/admin/query-customer</c> send (the partner's side of docs/plans/INTEGRATION-PLAN.md D13).</summary>
    public WebhookOptions Webhook { get; set; } = new();

    internal sealed class WebhookOptions
    {
        /// <summary>The Integration.Gateway base address (5083 locally, http://integration-gateway:8080 in compose).</summary>
        public string GatewayUrl { get; set; } = "http://localhost:5083";

        /// <summary>The partner key id (sent in X-Partner-Key), as issued by Integration.</summary>
        public string KeyId { get; set; } = string.Empty;

        /// <summary>The key's secret (the HMAC key), as issued by Integration once.</summary>
        public string Secret { get; set; } = string.Empty;
    }
}
