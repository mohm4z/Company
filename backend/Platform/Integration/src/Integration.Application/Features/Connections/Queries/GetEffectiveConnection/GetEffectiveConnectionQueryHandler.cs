using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Queries.GetEffectiveConnection;

public sealed class GetEffectiveConnectionQueryHandler(IConnectionConfigStore config, IClock clock)
{
    public async Task<Result<EffectiveConnectionDto>> Handle(string id, CancellationToken cancellationToken)
    {
        var connection = await config.GetConnectionAsync(id, cancellationToken);
        return connection is null
            ? ConnectionErrors.NotFound(id)
            : new EffectiveConnectionDto(connection.Id, connection.ConnectorId, connection.Enabled, connection.Version, Environment.MachineName, clock.UtcNow);
    }
}
