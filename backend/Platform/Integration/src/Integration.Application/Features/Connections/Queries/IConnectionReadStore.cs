using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;

namespace Integration.Application.Features.Connections.Queries;

/// <summary>Management reads of connections, straight from the database (no cache: an operator sees the committed state).</summary>
public interface IConnectionReadStore
{
    Task<IReadOnlyList<ConnectionRow>> ListAsync(CancellationToken cancellationToken);

    Task<ConnectionRow?> GetAsync(string id, CancellationToken cancellationToken);
}

/// <summary>A connection with its policies, which secrets are set (names and dates, never values) and the capabilities bound to it.</summary>
public sealed record ConnectionRow(
    string Id,
    string ConnectorId,
    string Name,
    bool Enabled,
    string SettingsJson,
    CallLogLevel LogLevel,
    long Version,
    DateTime ChangedAtUtc,
    string ChangedBy,
    IReadOnlyList<PolicyRow> Policies,
    IReadOnlyList<SecretRow> Secrets,
    IReadOnlyList<string> BoundCapabilities);

public sealed record PolicyRow(string OperationId, PolicyValues Values);

/// <summary>A secret that is set: its name and when. There is deliberately no value here.</summary>
public sealed record SecretRow(string Name, DateTime UpdatedAtUtc);
