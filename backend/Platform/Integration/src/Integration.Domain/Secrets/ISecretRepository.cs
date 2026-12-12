namespace Integration.Domain.Secrets;

public interface ISecretRepository
{
    Task<ConnectionSecret?> GetAsync(string connectionId, string name, CancellationToken cancellationToken);

    /// <summary>Every secret, tracked (key rotation re-encrypts them all).</summary>
    Task<IReadOnlyList<ConnectionSecret>> ListAllAsync(CancellationToken cancellationToken);

    void Add(ConnectionSecret secret);
}
