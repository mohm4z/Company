using Integration.Application.Abstractions;

namespace Integration.Application.Features.Connections.Queries.ListConnections;

/// <summary>Every connection, by id.</summary>
public sealed class ListConnectionsQueryHandler(IConnectionReadStore store, IConnectorCatalog catalog)
{
    public async Task<IReadOnlyList<ConnectionDto>> Handle(ConnectionAccess access, CancellationToken cancellationToken)
    {
        var rows = await store.ListAsync(cancellationToken);
        return rows.Select(row => row.ToDto(catalog.Find(row.ConnectorId), access)).ToList();
    }
}
