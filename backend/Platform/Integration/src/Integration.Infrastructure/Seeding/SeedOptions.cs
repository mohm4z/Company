namespace Integration.Infrastructure.Seeding;

/// <summary>
/// <c>Integration:Seed</c> (docs/plans/INTEGRATION-PLAN.md §10 "Code defaults vs dashboard"): connections, their secrets and
/// bindings that a development or test environment starts with. Applied by Integration.Api at start, and only to what
/// does not exist yet: once a connection or binding is in the database, the database (the dashboard) is the source of
/// truth and the seed never overwrites it.
/// <code>
/// "Integration": { "Seed": {
///   "Connections": [ { "Id": "mockpartner", "ConnectorId": "mockpartner", "Name": "Mock partner", "Enabled": true,
///                      "SettingsJson": "{\"baseUrl\":\"http://localhost:5099\"}", "Secrets": { "ApiKey": "..." } } ],
///   "Bindings": [ { "CapabilityId": "party-verification", "ConnectionId": "mockpartner", "Enabled": true } ] } }
/// </code>
/// </summary>
public sealed class SeedOptions
{
    public const string SectionName = "Integration:Seed";

    public List<SeedConnection> Connections { get; set; } = [];

    public List<SeedBinding> Bindings { get; set; } = [];

    /// <summary>Partners (inbound, §9) with keys; created only when missing, keys only when their id is missing.</summary>
    public List<SeedPartner> Partners { get; set; } = [];

    public bool IsEmpty => Connections.Count == 0 && Bindings.Count == 0 && Partners.Count == 0;

    public sealed class SeedConnection
    {
        public string Id { get; set; } = string.Empty;

        public string ConnectorId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public bool Enabled { get; set; }

        /// <summary>The settings as JSON (validated against the connector's schema).</summary>
        public string SettingsJson { get; set; } = "{}";

        /// <summary>Secret name → value; set only when the secret is not set yet.</summary>
        public Dictionary<string, string> Secrets { get; set; } = [];

        public override string ToString() => $"SeedConnection {{ Id = {Id}, ConnectorId = {ConnectorId} }}";
    }

    public sealed class SeedPartner
    {
        public string Id { get; set; } = string.Empty;

        public string ConnectorId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public bool Enabled { get; set; }

        public List<string> AllowedEvents { get; set; } = [];

        public List<string> AllowedQueries { get; set; } = [];

        public int RateLimitPerMinute { get; set; } = 600;

        /// <summary>Key id → secret (the HMAC key the partner signs with).</summary>
        public Dictionary<string, string> Keys { get; set; } = [];

        public override string ToString() => $"SeedPartner {{ Id = {Id}, ConnectorId = {ConnectorId} }}";
    }

    public sealed class SeedBinding
    {
        public string CapabilityId { get; set; } = string.Empty;

        public string ConnectionId { get; set; } = string.Empty;

        public bool Enabled { get; set; } = true;
    }
}
