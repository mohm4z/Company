using BB.Caching;
using Integration.Application.Features.Configuration;
using Integration.Domain.Shared;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Infrastructure.Caching;

/// <summary>
/// Connections and bindings for the runtime (docs/plans/INTEGRATION-PLAN.md §10 "Config cache"), through <c>BB.Caching</c>:
/// L1 per pod + Redis, tagged per connection and for all bindings, dropped on every pod through the Redis backplane when
/// a command handler invalidates the tag after its commit. Entries live 30 s at most, so a lost invalidation (Redis
/// down) heals within 30 s.
/// </summary>
internal sealed class CachedConnectionConfigStore(HybridCache cache, IServiceScopeFactory scopes) : IConnectionConfigStore
{
    /// <summary>Bump when <see cref="ConnectionConfig"/> or <see cref="BindingConfig"/> change shape.</summary>
    public const int Version = 1;

    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private static readonly HybridCacheEntryOptions Entry = new() { Expiration = Lifetime, LocalCacheExpiration = Lifetime };

    public static string ConnectionKey(string id) => CacheKey.For("connection-config", Version, id);

    public static string BindingKey(string capabilityId) => CacheKey.For("binding-config", Version, capabilityId);

    public async Task<ConnectionConfig?> GetConnectionAsync(string connectionId, CancellationToken cancellationToken)
    {
        if (!Ids.IsValid(connectionId))
        {
            return null;
        }

        return await cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, string Id), ConnectionConfig?>(
            ConnectionKey(connectionId),
            (scopes, connectionId),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                var connection = await db.Connections.AsNoTracking().Include(c => c.Policies).FirstOrDefaultAsync(c => c.Id == state.Id, token);
                return connection is null
                    ? null
                    : new ConnectionConfig(
                        connection.Id, connection.ConnectorId, connection.Enabled, connection.SettingsJson, connection.LogLevel, connection.Version,
                        connection.Policies.ToDictionary(p => p.OperationId, p => p.Values, StringComparer.Ordinal));
            },
            Entry,
            [IntegrationCache.ConnectionTag(connectionId)],
            cancellationToken);
    }

    public async Task<BindingConfig?> GetBindingAsync(string capabilityId, CancellationToken cancellationToken)
    {
        if (!Ids.IsValid(capabilityId))
        {
            return null;
        }

        return await cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, string Id), BindingConfig?>(
            BindingKey(capabilityId),
            (scopes, capabilityId),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                return await db.Bindings.AsNoTracking().Where(b => b.Id == state.Id)
                    .Select(b => new BindingConfig(b.Id, b.ConnectionId, b.Enabled, b.Version))
                    .FirstOrDefaultAsync(token);
            },
            Entry,
            [IntegrationCache.BindingsTag],
            cancellationToken);
    }
}
