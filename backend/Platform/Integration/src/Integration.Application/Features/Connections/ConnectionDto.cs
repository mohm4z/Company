using System.Text.Json;
using Integration.Contracts.Operations;
using Integration.Domain.Connections.Enums;

namespace Integration.Application.Features.Connections;

/// <summary>
/// A connection for the dashboard (docs/plans/INTEGRATION-PLAN.md §11). Secrets appear only as names with "set on …";
/// <see cref="Actions"/> lists what the caller may do; <see cref="Version"/> goes back in <c>If-Match</c>.
/// </summary>
public sealed record ConnectionDto(
    string Id,
    string ConnectorId,
    string? ConnectorName,
    string Name,
    bool Enabled,
    CallLogLevel LogLevel,
    JsonElement Settings,
    IReadOnlyList<ConnectionPolicyDto> Policies,
    IReadOnlyList<ConnectionSecretDto> Secrets,
    IReadOnlyList<string> BoundCapabilities,
    IReadOnlyList<string> Actions,
    long Version,
    DateTime ChangedAtUtc,
    string ChangedBy);

/// <summary>The policy of one operation the connector implements; <see cref="IsDefault"/> when nobody set it.</summary>
public sealed record ConnectionPolicyDto(
    string OperationId,
    OperationMode Mode,
    bool IsDefault,
    int TimeoutMs,
    int MaxAttempts,
    int RetryInitialDelayMs,
    int RetryMaxDelayMs,
    int BreakerFailureRatioPercent,
    int BreakerMinimumThroughput,
    int BreakerBreakSeconds,
    int ConcurrencyLimit,
    int RateLimitPerSecond,
    bool Ordered);

/// <summary>A secret the connector needs: whether it is set and when. Never a value.</summary>
public sealed record ConnectionSecretDto(string Name, bool IsSet, DateTime? UpdatedAtUtc);

/// <summary>What the caller may do, from their permissions (the server checks again on every change).</summary>
public sealed record ConnectionAccess(bool CanManage, bool CanManageSecrets)
{
    public static ConnectionAccess ReadOnly { get; } = new(false, false);
}

/// <summary>Names of <see cref="ConnectionDto.Actions"/>.</summary>
public static class ConnectionActions
{
    public const string Enable = "enable";
    public const string Disable = "disable";
    public const string EditSettings = "editSettings";
    public const string EditPolicies = "editPolicies";
    public const string Test = "test";
    public const string SetSecrets = "setSecrets";
}
