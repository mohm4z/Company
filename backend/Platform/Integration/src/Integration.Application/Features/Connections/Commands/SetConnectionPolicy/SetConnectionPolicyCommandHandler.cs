using BB.Application.Caching;
using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Commands.SetConnectionPolicy;

/// <summary>Sets the timeout, retry, circuit-breaker and limit values of one operation the connection's connector implements.</summary>
public sealed class SetConnectionPolicyCommandHandler(
    IConnectionRepository connections, IConnectorCatalog catalog, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, ICacheInvalidator cache)
{
    public async Task<Result> Handle(SetConnectionPolicyCommand command, CancellationToken cancellationToken)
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

        if (!connector.Operations.Contains(command.OperationId, StringComparer.Ordinal))
        {
            return Result.Failure(ConnectionErrors.OperationNotImplemented(command.OperationId));
        }

        var set = connection.SetPolicy(command.OperationId, command.Values, clock.UtcNow, Actor.Of(user));
        if (set.IsFailure)
        {
            return set;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.InvalidateAsync(IntegrationCache.ConnectionTag(connection.Id));
        return Result.Success();
    }
}
