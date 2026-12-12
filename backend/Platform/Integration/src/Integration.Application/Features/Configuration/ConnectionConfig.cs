using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;

namespace Integration.Application.Features.Configuration;

/// <summary>A connection as the runtime uses it (cached; never holds a secret).</summary>
public sealed record ConnectionConfig(
    string Id,
    string ConnectorId,
    bool Enabled,
    string SettingsJson,
    CallLogLevel LogLevel,
    long Version,
    IReadOnlyDictionary<string, PolicyValues> Policies)
{
    public PolicyValues PolicyFor(string operationId) => Policies.TryGetValue(operationId, out var values) ? values : PolicyValues.Default;
}

/// <summary>A binding as the runtime uses it (cached).</summary>
public sealed record BindingConfig(string CapabilityId, string ConnectionId, bool Enabled, long Version);
