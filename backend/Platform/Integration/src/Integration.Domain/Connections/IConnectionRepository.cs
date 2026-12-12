namespace Integration.Domain.Connections;

public interface IConnectionRepository
{
    /// <summary>The connection with its policies, tracked for change.</summary>
    Task<Connection?> GetAsync(string id, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string id, CancellationToken cancellationToken);

    void Add(Connection connection);
}
