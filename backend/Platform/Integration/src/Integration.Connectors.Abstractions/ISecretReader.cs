namespace Integration.Connectors.Abstractions;

/// <summary>
/// The connection's secrets, decrypted on demand (docs/plans/INTEGRATION-PLAN.md D16). Never log a value, never put one in an
/// exception message or a result.
/// </summary>
public interface ISecretReader
{
    /// <summary>The secret, or null when it was never set.</summary>
    ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken);
}

/// <summary>A secret the connector needs is not set on the connection (the call is <c>NotConfigured</c>).</summary>
public sealed class SecretNotSetException(string connectionId, string name)
    : Exception($"Secret '{name}' of connection '{connectionId}' is not set.")
{
    public string ConnectionId { get; } = connectionId;

    public string SecretName { get; } = name;
}

public static class SecretReaderExtensions
{
    /// <summary>The secret; <see cref="SecretNotSetException"/> when it was never set.</summary>
    public static async ValueTask<string> GetRequiredAsync(this ISecretReader secrets, ConnectorContext context, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(context);
        return await secrets.GetAsync(name, cancellationToken) ?? throw new SecretNotSetException(context.ConnectionId, name);
    }
}
