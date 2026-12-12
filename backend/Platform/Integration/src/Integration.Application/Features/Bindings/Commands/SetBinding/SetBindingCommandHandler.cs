using BB.Application.Caching;
using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Contracts.Operations;
using Integration.Domain.Bindings;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Bindings.Commands.SetBinding;

/// <summary>Points a capability to a connection whose connector implements it (docs/plans/INTEGRATION-PLAN.md D4, §11).</summary>
public sealed class SetBindingCommandHandler(
    IBindingRepository bindings,
    IConnectionRepository connections,
    IConnectorCatalog catalog,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user,
    ICacheInvalidator cache)
{
    public async Task<Result> Handle(SetBindingCommand command, CancellationToken cancellationToken)
    {
        if (!IntegrationCapabilities.All.Contains(command.CapabilityId, StringComparer.Ordinal))
        {
            return Result.Failure(BindingErrors.CapabilityUnknown(command.CapabilityId));
        }

        if (string.IsNullOrWhiteSpace(command.ConnectionId))
        {
            return Result.Failure(Error.Validation("Binding.Connection.Required", "Pick the connection that serves the capability.", "connectionId"));
        }

        var binding = await bindings.GetAsync(command.CapabilityId, cancellationToken);
        if (binding is not null)
        {
            var current = Concurrency.Check(binding, command.Version);
            if (current.IsFailure)
            {
                return current;
            }
        }
        else if (command.Version is not null)
        {
            // The client thinks it changes an existing binding, but there is none (someone removed it, or another environment).
            return Result.Failure(Concurrency.Conflict);
        }

        var connection = await connections.GetAsync(command.ConnectionId, cancellationToken);
        if (connection is null)
        {
            return Result.Failure(BindingErrors.ConnectionUnknown(command.ConnectionId));
        }

        var connector = catalog.Find(connection.ConnectorId);
        if (connector is null)
        {
            return Result.Failure(ConnectionErrors.ConnectorUnknown(connection.ConnectorId));
        }

        if (!connector.Capabilities().Contains(command.CapabilityId, StringComparer.Ordinal))
        {
            return Result.Failure(BindingErrors.ConnectorDoesNotServe(connection.Id, command.CapabilityId));
        }

        var now = clock.UtcNow;
        if (binding is null)
        {
            bindings.Add(Binding.Create(command.CapabilityId, connection.Id, command.Enabled, now, Actor.Of(user)));
        }
        else if (!binding.Change(connection.Id, command.Enabled, now, Actor.Of(user)))
        {
            return Result.Success();
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.InvalidateAsync(IntegrationCache.BindingsTag);
        return Result.Success();
    }
}
