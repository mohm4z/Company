namespace Integration.Application.Features.Configuration;

/// <summary>
/// Decrypted secrets for the connector context. Cached in this pod's memory only (L1, 5 minutes), never in Redis, and
/// dropped with the connection's tag when a secret changes.
/// </summary>
public interface ISecretStore
{
    ValueTask<string?> GetAsync(string connectionId, string name, CancellationToken cancellationToken);
}
