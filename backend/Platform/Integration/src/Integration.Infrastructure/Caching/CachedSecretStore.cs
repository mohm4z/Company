using BB.Caching;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Domain.Shared;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Infrastructure.Caching;

/// <summary>
/// Decrypted secrets (docs/plans/INTEGRATION-PLAN.md §10): cached in this pod's memory only — the distributed cache (Redis) is
/// switched off for these entries in both directions — for 5 minutes, tagged with the connection, so setting a secret
/// drops every pod's copy through the backplane.
/// </summary>
internal sealed class CachedSecretStore(HybridCache cache, IServiceScopeFactory scopes) : ISecretStore
{
    public const int Version = 1;

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>L1 only: never read from or written to Redis.</summary>
    internal static readonly HybridCacheEntryOptions Entry = new()
    {
        Expiration = Lifetime,
        LocalCacheExpiration = Lifetime,
        Flags = HybridCacheEntryFlags.DisableDistributedCache,
    };

    public static string Key(string connectionId, string name) => CacheKey.For("secret", Version, $"{connectionId}.{name}");

    public async ValueTask<string?> GetAsync(string connectionId, string name, CancellationToken cancellationToken)
    {
        if (!Ids.IsValid(connectionId) || string.IsNullOrWhiteSpace(name) || name.Contains(':') || name.Any(char.IsWhiteSpace))
        {
            return null;
        }

        return await cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, string Id, string Name), string?>(
            Key(connectionId, name),
            (scopes, connectionId, name),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                var secret = await db.Secrets.AsNoTracking().FirstOrDefaultAsync(s => s.ConnectionId == state.Id && s.Name == state.Name, token);
                return secret is null ? null : scope.ServiceProvider.GetRequiredService<ISecretProtector>().Unprotect(secret.Value);
            },
            Entry,
            [IntegrationCache.ConnectionTag(connectionId)],
            cancellationToken);
    }
}
