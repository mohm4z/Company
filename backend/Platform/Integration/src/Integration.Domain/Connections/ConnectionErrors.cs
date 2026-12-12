using BB.Domain;
using Integration.Domain.Shared;

namespace Integration.Domain.Connections;

/// <summary>Errors of the Connections aggregate.</summary>
public static class ConnectionErrors
{
    public const int NameMaxLength = 200;

    public static readonly Error IdInvalid = Error.Validation(
        "Connection.Id.Invalid", $"Use lower case letters, digits, '.' and '-', starting with a letter, at most {Ids.MaxLength} characters.", "id");

    public static readonly Error NameRequired = Error.Validation("Connection.Name.Required", "Name is required.", "name");

    public static readonly Error NameTooLong = Error.Validation("Connection.Name.TooLong", $"Name must be at most {NameMaxLength} characters.", "name");

    public static readonly Error SettingsRequired = Error.Validation("Connection.Settings.Required", "Settings are required.", "settings");

    public static Error NotFound(string id) => Error.NotFound("Connection.NotFound", $"Connection '{id}' was not found.");

    public static Error OperationNotImplemented(string operationId) => Error.Validation(
        "Connection.Operation.NotImplemented", $"The connection's connector does not implement '{operationId}'.", "operationId");

    public static Error ConnectorUnknown(string connectorId) => Error.Conflict(
        "Connection.Connector.Unknown", $"Connector '{connectorId}' is not part of this build of Integration.");

    public static Error SecretUnknown(string name) => Error.NotFound(
        "Connection.Secret.Unknown", $"The connection's connector has no secret named '{name}'.");

    public static Error SettingInvalid(string field, string message) => Error.Validation("Connection.Settings.Invalid", message, field.Length == 0 ? "settings" : $"settings.{field}");
}
