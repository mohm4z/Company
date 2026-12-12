using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;

namespace Identity.Infrastructure.Clients;

/// <summary>
/// Hashes and checks a client's <b>second</b> secret, so a machine client can rotate its secret without downtime
/// (docs/plans/INTEGRATION-PLAN.md §5.1): the new secret is added next to the old one, every caller moves to the new one,
/// then the old one is removed.
/// </summary>
public interface ISecondaryClientSecrets
{
    /// <summary>Name of the application property holding the hash of the second secret.</summary>
    const string PropertyName = "secondary_client_secret";

    /// <summary>The same one-way hash OpenIddict stores for the primary secret.</summary>
    ValueTask<string> HashAsync(string secret, CancellationToken cancellationToken = default);
}

/// <summary>
/// OpenIddict's application manager, which accepts either the primary client secret (OpenIddict's own column) or the
/// second one (a hash in the application's properties, <see cref="ISecondaryClientSecrets.PropertyName"/>).
/// </summary>
public sealed class RotatingSecretApplicationManager<TApplication>(
    IOpenIddictApplicationCache<TApplication> cache,
    ILogger<OpenIddictApplicationManager<TApplication>> logger,
    IOptionsMonitor<OpenIddictCoreOptions> options,
    IOpenIddictApplicationStore<TApplication> store)
    : OpenIddictApplicationManager<TApplication>(cache, logger, options, store), ISecondaryClientSecrets
    where TApplication : class
{
    public ValueTask<string> HashAsync(string secret, CancellationToken cancellationToken = default) =>
        ObfuscateClientSecretAsync(secret, cancellationToken);

    public override async ValueTask<bool> ValidateClientSecretAsync(
        TApplication application, string secret, CancellationToken cancellationToken = default)
    {
        if (await base.ValidateClientSecretAsync(application, secret, cancellationToken))
        {
            return true;
        }

        var properties = await GetPropertiesAsync(application, cancellationToken);
        return properties.TryGetValue(ISecondaryClientSecrets.PropertyName, out var hash)
            && hash.ValueKind == JsonValueKind.String
            && hash.GetString() is { Length: > 0 } comparand
            && await ValidateClientSecretAsync(secret, comparand, cancellationToken);
    }
}
