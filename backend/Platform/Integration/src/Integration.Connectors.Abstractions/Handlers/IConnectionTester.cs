namespace Integration.Connectors.Abstractions.Handlers;

/// <summary>
/// "Test connection" from the dashboard (docs/plans/INTEGRATION-PLAN.md §6, §11): one cheap, read-only vendor call that
/// proves the settings and secrets work. Never changes anything at the vendor.
/// </summary>
public interface IConnectionTester
{
    Task<ConnectorResult<ConnectionTestInfo>> TestAsync(ConnectorContext context, CancellationToken cancellationToken);
}

/// <summary>What the tester learned, for the operator (no secret values, no personal data).</summary>
public sealed record ConnectionTestInfo(string Message);
