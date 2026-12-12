using BB.Caching;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Sales.Application.Features.Warehouses;
using Sales.Application.Features.Warehouses.Queries;

namespace Sales.Infrastructure.Caching;

/// <summary>
/// Caches the list of active warehouses (Sales' copy, the customer form's drop-down) around the Oracle read store
/// (docs/plans/CACHING-REALTIME-PLAN.md §5). The entry carries <see cref="WarehouseCache.Tag"/>, which the projection
/// invalidates after each inbox save. The source runs in its own DI scope (a factory may outlive its request).
/// </summary>
internal sealed class CachedWarehouseReadStore(IServiceScopeFactory scopes, HybridCache cache) : IWarehouseReadStore
{
    /// <summary>DI key of the uncached read store (Oracle).</summary>
    public const string SourceKey = "source";

    /// <summary>Bump when <see cref="WarehouseDto"/> changes shape (rule 3).</summary>
    public const int Version = 1;

    public static readonly string ActiveKey = CacheKey.For("warehouses", Version, "active");

    private static readonly string[] Tags = [WarehouseCache.Tag];

    public Task<IReadOnlyList<WarehouseDto>> ListActiveAsync(CancellationToken cancellationToken) =>
        cache.GetOrCreateAsync<IServiceScopeFactory, IReadOnlyList<WarehouseDto>>(
            ActiveKey,
            scopes,
            static async (scopes, token) =>
            {
                await using var scope = scopes.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredKeyedService<IWarehouseReadStore>(SourceKey).ListActiveAsync(token);
            },
            tags: Tags,
            cancellationToken: cancellationToken).AsTask();
}
