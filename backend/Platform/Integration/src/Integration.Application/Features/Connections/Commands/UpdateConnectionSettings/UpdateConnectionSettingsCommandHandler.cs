using BB.Application.Caching;
using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Connectors.Abstractions.Settings;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Commands.UpdateConnectionSettings;

/// <summary>
/// Validates the settings against the connector's JSON Schema (and, outside Development, its allowed hosts), stores their
/// canonical JSON and drops the connection from every pod's cache.
/// </summary>
public sealed class UpdateConnectionSettingsCommandHandler(
    IConnectionRepository connections,
    IConnectorCatalog catalog,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user,
    ICacheInvalidator cache,
    IntegrationApplicationOptions options)
{
    public async Task<Result> Handle(UpdateConnectionSettingsCommand command, CancellationToken cancellationToken)
    {
        var connection = await connections.GetAsync(command.Id, cancellationToken);
        if (connection is null)
        {
            return Result.Failure(ConnectionErrors.NotFound(command.Id));
        }

        var current = Concurrency.Check(connection, command.Version);
        if (current.IsFailure)
        {
            return current;
        }

        var connector = catalog.Find(connection.ConnectorId);
        if (connector is null)
        {
            return Result.Failure(ConnectionErrors.ConnectorUnknown(connection.ConnectorId));
        }

        var settings = ConnectorSettings.Validate(connector, command.Settings, options.EnforceAllowedHosts);
        if (!settings.IsValid)
        {
            return Result.Failure([.. settings.Errors.Select(e => ConnectionErrors.SettingInvalid(e.Field, e.Message))]);
        }

        var changed = connection.ChangeSettings(settings.Json!, command.Name, command.LogLevel, clock.UtcNow, Actor.Of(user));
        if (changed.IsFailure)
        {
            return changed;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.InvalidateAsync(IntegrationCache.ConnectionTag(connection.Id));
        return Result.Success();
    }
}
