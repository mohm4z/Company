using Integration.Application.Features.Configuration;
using Integration.Connectors.Abstractions;

namespace Integration.Infrastructure.Connectors;

/// <summary>The connector's view of one connection's secrets.</summary>
internal sealed class CachedSecretReader(ISecretStore store, string connectionId) : ISecretReader
{
    public ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken) => store.GetAsync(connectionId, name, cancellationToken);
}
