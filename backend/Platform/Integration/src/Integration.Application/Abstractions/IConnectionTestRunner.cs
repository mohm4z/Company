using Integration.Domain.Calls.Enums;

namespace Integration.Application.Abstractions;

/// <summary>
/// Runs a connector's <c>IConnectionTester</c> against a connection as the runtime sees it (cached configuration and
/// secrets, the connector's HTTP client, the operation timeout).
/// </summary>
public interface IConnectionTestRunner
{
    Task<ConnectionTestRun> RunAsync(string connectionId, Guid callId, CancellationToken cancellationToken);
}

/// <summary>What a test run did. <see cref="Detail"/> is for operators and holds no secret.</summary>
public sealed record ConnectionTestRun(CallOutcome Outcome, string? Detail, int DurationMs, string? ErrorId);
