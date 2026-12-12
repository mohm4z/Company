namespace BB.Security.ServiceTokens;

/// <summary>
/// Service tokens (OAuth <c>client_credentials</c>) of this deployable's machine client, for calls to other services
/// (docs/plans/INTEGRATION-PLAN.md §5.1, D10). One token per (client, audience, scope), cached and renewed at 80 % of its
/// lifetime; one request to Identity at a time per key, so a burst of calls never makes a burst of token requests.
/// </summary>
public interface IServiceTokenProvider
{
    /// <summary>
    /// A valid access token for <paramref name="audience"/> (the target service, e.g. <c>sales</c>) with
    /// <paramref name="scope"/> (e.g. <c>sales.internal</c>). Waits only when there is no valid token yet.
    /// </summary>
    /// <exception cref="ServiceTokenException">Identity refused the request or could not be reached, and no valid token is cached.</exception>
    ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken = default);
}

/// <summary>No service token could be obtained. The message never contains the secret.</summary>
public sealed class ServiceTokenException(string message, Exception? innerException = null) : Exception(message, innerException);
