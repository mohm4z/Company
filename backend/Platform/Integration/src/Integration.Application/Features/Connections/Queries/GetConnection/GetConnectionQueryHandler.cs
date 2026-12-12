using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Queries.GetConnection;

public sealed class GetConnectionQueryHandler(IConnectionReadStore store, IConnectorCatalog catalog)
{
    public async Task<Result<ConnectionDto>> Handle(GetConnectionQuery query, CancellationToken cancellationToken)
    {
        var row = await store.GetAsync(query.Id, cancellationToken);
        return row is null ? ConnectionErrors.NotFound(query.Id) : row.ToDto(catalog.Find(row.ConnectorId), query.Access);
    }
}
