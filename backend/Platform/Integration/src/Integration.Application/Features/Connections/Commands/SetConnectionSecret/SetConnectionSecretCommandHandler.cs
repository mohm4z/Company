using BB.Application.Caching;
using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Connections;
using Integration.Domain.Secrets;

namespace Integration.Application.Features.Connections.Commands.SetConnectionSecret;

/// <summary>
/// Encrypts the value with the active master key and stores it (docs/plans/INTEGRATION-PLAN.md D16). Write-only: the response
/// is 204. The audit entry records that the secret changed (its name and key id), never the value.
/// </summary>
public sealed class SetConnectionSecretCommandHandler(
    IConnectionRepository connections,
    ISecretRepository secrets,
    IConnectorCatalog catalog,
    ISecretProtector protector,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user,
    ICacheInvalidator cache)
{
    public const int MaxValueLength = 4000;

    public async Task<Result> Handle(SetConnectionSecretCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Value))
        {
            return Result.Failure(Error.Validation("Secret.Value.Required", "The secret value is required.", "value"));
        }

        if (command.Value.Length > MaxValueLength)
        {
            return Result.Failure(Error.Validation("Secret.Value.TooLong", $"The secret value must be at most {MaxValueLength} characters.", "value"));
        }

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

        if (!connector.SecretNames.Contains(command.Name, StringComparer.Ordinal))
        {
            return Result.Failure(ConnectionErrors.SecretUnknown(command.Name));
        }

        var now = clock.UtcNow;
        var actor = Actor.Of(user);
        var value = protector.Protect(command.Value);
        var secret = await secrets.GetAsync(connection.Id, command.Name, cancellationToken);
        if (secret is null)
        {
            secrets.Add(ConnectionSecret.Create(connection.Id, command.Name, value, now, actor));
        }
        else
        {
            secret.Replace(value, now, actor);
        }

        connection.SecretChanged(now, actor);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // Drops the decrypted copy every pod holds in memory (and the connection's cached version).
        await cache.InvalidateAsync(IntegrationCache.ConnectionTag(connection.Id));
        return Result.Success();
    }
}
