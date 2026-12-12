using BB.Domain;
using Integration.Domain.Connections.Enums;
using Integration.Domain.Shared;

namespace Integration.Domain.Connections;

/// <summary>
/// The configured instance of a connector in this environment (docs/plans/INTEGRATION-PLAN.md §3, §10 <c>INT_CONNECTIONS</c>):
/// enabled flag, settings (validated by the application against the connector's schema), logging level and the
/// per-operation policies. Secrets are a separate aggregate (<c>INT_SECRETS</c>) that no read path loads with it.
/// Every change by a person raises <see cref="Version"/> (optimistic concurrency, <c>If-Match</c>).
/// </summary>
public sealed class Connection : AggregateRoot<string>, IVersioned
{
    private readonly List<ConnectionPolicy> _policies = [];

    private Connection(string id, string connectorId, string name, string settingsJson, bool enabled, DateTime nowUtc, string changedBy)
        : base(id)
    {
        ConnectorId = connectorId;
        Name = name;
        SettingsJson = settingsJson;
        Enabled = enabled;
        LogLevel = CallLogLevel.Metadata;
        CreatedAtUtc = nowUtc;
        ChangedAtUtc = nowUtc;
        ChangedBy = changedBy;
    }

    public string ConnectorId { get; private init; }

    public string Name { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>The settings as canonical JSON of the connector's settings type.</summary>
    public string SettingsJson { get; private set; }

    public CallLogLevel LogLevel { get; private set; }

    public long Version { get; private set; } = 1;

    public DateTime CreatedAtUtc { get; private init; }

    public DateTime ChangedAtUtc { get; private set; }

    /// <summary>Who made the last change: a user id, or <c>system:&lt;service&gt;</c> for seeding.</summary>
    public string ChangedBy { get; private set; }

    public IReadOnlyList<ConnectionPolicy> Policies => _policies.AsReadOnly();

    public static Result<Connection> Create(string? id, string connectorId, string? name, string settingsJson, bool enabled, DateTime nowUtc, string changedBy)
    {
        var errors = new List<Error>();
        if (!Ids.IsValid(id))
        {
            errors.Add(ConnectionErrors.IdInvalid);
        }

        var trimmedName = ValidateName(name, errors);
        if (string.IsNullOrWhiteSpace(settingsJson))
        {
            errors.Add(ConnectionErrors.SettingsRequired);
        }

        return errors.Count > 0
            ? Result.Failure<Connection>([.. errors])
            : new Connection(id!, connectorId, trimmedName, settingsJson, enabled, nowUtc, changedBy);
    }

    /// <summary>Replaces the settings (already validated against the connector's schema) and, when given, the name and log level.</summary>
    public Result ChangeSettings(string settingsJson, string? name, CallLogLevel? logLevel, DateTime nowUtc, string changedBy)
    {
        var errors = new List<Error>();
        var trimmedName = name is null ? Name : ValidateName(name, errors);
        if (string.IsNullOrWhiteSpace(settingsJson))
        {
            errors.Add(ConnectionErrors.SettingsRequired);
        }

        if (errors.Count > 0)
        {
            return Result.Failure([.. errors]);
        }

        SettingsJson = settingsJson;
        Name = trimmedName;
        LogLevel = logLevel ?? LogLevel;
        Touch(nowUtc, changedBy);
        return Result.Success();
    }

    /// <summary>Turns the connection on or off. False when it already was (nothing changes, the version stays).</summary>
    public bool SetEnabled(bool enabled, DateTime nowUtc, string changedBy)
    {
        if (Enabled == enabled)
        {
            return false;
        }

        Enabled = enabled;
        Touch(nowUtc, changedBy);
        return true;
    }

    /// <summary>Sets the policy of one operation (the caller checked that the connector implements it).</summary>
    public Result SetPolicy(string operationId, PolicyValues values, DateTime nowUtc, string changedBy)
    {
        ArgumentNullException.ThrowIfNull(values);
        var valid = values.Validate();
        if (valid.IsFailure)
        {
            return valid;
        }

        var existing = _policies.FirstOrDefault(p => p.OperationId == operationId);
        if (existing is null)
        {
            _policies.Add(new ConnectionPolicy(Id, operationId, values));
        }
        else
        {
            existing.Apply(values);
        }

        Touch(nowUtc, changedBy);
        return Result.Success();
    }

    /// <summary>The policy of <paramref name="operationId"/>, or the code default.</summary>
    public PolicyValues PolicyFor(string operationId) =>
        _policies.FirstOrDefault(p => p.OperationId == operationId)?.Values ?? PolicyValues.Default;

    /// <summary>A secret of the connection was set or replaced: the connection counts as changed.</summary>
    public void SecretChanged(DateTime nowUtc, string changedBy) => Touch(nowUtc, changedBy);

    private void Touch(DateTime nowUtc, string changedBy)
    {
        ChangedAtUtc = nowUtc;
        ChangedBy = changedBy;
        Version++;
    }

    private static string ValidateName(string? name, List<Error> errors)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            errors.Add(ConnectionErrors.NameRequired);
        }
        else if (trimmed.Length > ConnectionErrors.NameMaxLength)
        {
            errors.Add(ConnectionErrors.NameTooLong);
        }

        return trimmed;
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private Connection()
        : base(default!)
    {
    }
#pragma warning restore CS8618
}
