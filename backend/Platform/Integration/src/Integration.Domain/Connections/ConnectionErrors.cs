using BB.Domain;
using Integration.Domain.Errors;
using Integration.Domain.Shared;

namespace Integration.Domain.Connections;

/// <summary>
/// Errors of the Connections aggregate, built from the Integration catalog (<see cref="IntegrationErrorCodes"/>). Messages
/// name no ids (Constitution 5.4); a connector's own reason for a bad setting stays the English detail.
/// </summary>
public static class ConnectionErrors
{
    public const int NameMaxLength = 200;

    public static readonly Error IdInvalid = IntegrationErrorCodes.Connection.Id.Invalid.ToError(("max", Ids.MaxLength));

    public static readonly Error NameRequired = IntegrationErrorCodes.Connection.Name.Required.ToError();

    public static readonly Error NameTooLong = IntegrationErrorCodes.Connection.Name.TooLong.ToError(("max", NameMaxLength));

    public static readonly Error SettingsRequired = IntegrationErrorCodes.Connection.Settings.Required.ToError();

    public static Error NotFound(string id) => IntegrationErrorCodes.Connection.NotFound.ToError();

    public static Error OperationNotImplemented(string operationId) => IntegrationErrorCodes.Connection.Operation.NotImplemented.ToError();

    public static Error ConnectorUnknown(string connectorId) => IntegrationErrorCodes.Connection.Connector.Unknown.ToError();

    /// <summary>The connector declares no secret of this name (also <see cref="Secrets.ConnectionSecret.ValidateName"/>).</summary>
    public static Error SecretUnknown(string name) => IntegrationErrorCodes.Connection.Secret.Unknown.ToError();

    /// <summary>A setting the connector refused: its own English reason, on <c>settings.&lt;field&gt;</c>.</summary>
    public static Error SettingInvalid(string field, string message) =>
        IntegrationErrorCodes.Connection.Settings.Invalid.ToError(field.Length == 0 ? "settings" : $"settings.{field}") with { Message = message };
}
