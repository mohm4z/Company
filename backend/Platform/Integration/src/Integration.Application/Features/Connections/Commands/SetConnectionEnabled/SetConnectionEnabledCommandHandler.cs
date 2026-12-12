using BB.Application.Caching;
using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Commands.SetConnectionEnabled;

/// <summary>
/// Enables or disables a connection. After the commit every pod drops its cached copy through the Redis backplane, so
/// calls on any pod see the change within about a second (docs/plans/INTEGRATION-PLAN.md §10, §15).
/// </summary>
public sealed class SetConnectionEnabledCommandHandler(
    IConnectionRepository connections, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, ICacheInvalidator cache)
{
    public async Task<Result> Handle(SetConnectionEnabledCommand command, CancellationToken cancellationToken)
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

        if (connection.SetEnabled(command.Enabled, clock.UtcNow, Actor.Of(user)))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await cache.InvalidateAsync(IntegrationCache.ConnectionTag(connection.Id));
        }

        return Result.Success();
    }
}
