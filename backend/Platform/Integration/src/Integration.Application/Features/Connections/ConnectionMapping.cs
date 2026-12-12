using System.Text.Json;
using Integration.Application.Features.Connections.Queries;
using Integration.Connectors.Abstractions;
using Integration.Contracts.Operations;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections;

internal static class ConnectionMapping
{
    public static ConnectionDto ToDto(this ConnectionRow row, ConnectorDescriptor? connector, ConnectionAccess access)
    {
        using var settings = JsonDocument.Parse(row.SettingsJson);
        var operations = connector?.OperationInfos().ToList() ?? [];
        var policies = operations
            .Select(operation => Policy(operation, row.Policies.FirstOrDefault(p => p.OperationId == operation.Id)))
            .ToList();
        // Every secret the connector declares, set or not; a stored secret the connector no longer declares is still listed.
        var secretNames = (connector?.SecretNames ?? []).Union(row.Secrets.Select(s => s.Name), StringComparer.Ordinal);
        var secrets = secretNames
            .Select(name => row.Secrets.FirstOrDefault(s => s.Name == name) is { } set
                ? new ConnectionSecretDto(name, true, set.UpdatedAtUtc)
                : new ConnectionSecretDto(name, false, null))
            .ToList();

        return new ConnectionDto(
            row.Id, row.ConnectorId, connector?.NameEn, row.Name, row.Enabled, row.LogLevel, settings.RootElement.Clone(),
            policies, secrets, row.BoundCapabilities, Actions(row, connector, access), row.Version, row.ChangedAtUtc, row.ChangedBy);
    }

    private static ConnectionPolicyDto Policy(OperationInfo operation, PolicyRow? row)
    {
        var v = row?.Values ?? PolicyValues.Default;
        return new ConnectionPolicyDto(
            operation.Id, operation.Mode, row is null, v.TimeoutMs, v.MaxAttempts, v.RetryInitialDelayMs, v.RetryMaxDelayMs,
            v.BreakerFailureRatioPercent, v.BreakerMinimumThroughput, v.BreakerBreakSeconds, v.ConcurrencyLimit, v.RateLimitPerSecond, v.Ordered);
    }

    private static List<string> Actions(ConnectionRow row, ConnectorDescriptor? connector, ConnectionAccess access)
    {
        var actions = new List<string>();
        if (connector is null)
        {
            // The connector is not in this build: nothing can run it; only reading remains.
            return actions;
        }

        if (access.CanManage)
        {
            actions.Add(row.Enabled ? ConnectionActions.Disable : ConnectionActions.Enable);
            actions.AddRange([ConnectionActions.EditSettings, ConnectionActions.EditPolicies, ConnectionActions.Test]);
        }

        if (access.CanManageSecrets && connector.SecretNames.Count > 0)
        {
            actions.Add(ConnectionActions.SetSecrets);
        }

        return actions;
    }
}
