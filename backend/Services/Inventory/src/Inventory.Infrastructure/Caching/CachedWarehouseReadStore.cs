using BB.Application.Paging;
using BB.Caching;
using Inventory.Application.Features.Warehouses.Queries;
using Inventory.Application.Features.Warehouses;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Infrastructure.Caching;

/// <summary>
/// Caches warehouse reads around the Oracle read store (docs/plans/CACHING-REALTIME-PLAN.md §5): by id, and the list pages
/// without a search term (warehouses are a small, bounded lookup). Searches are not cached (rule 4). Every entry carries
/// <see cref="WarehouseCache.Tag"/>, which the command handlers invalidate after their commit.
/// <para>
/// The source runs in its own DI scope: when a factory outlives its request (soft timeout with a stale value), it must
/// not use the request's DbContext after the request disposed it.
/// </para>
/// </summary>
internal sealed class CachedWarehouseReadStore(
    [FromKeyedServices(CachedWarehouseReadStore.SourceKey)] IWarehouseReadStore source,
    IServiceScopeFactory scopes,
    HybridCache cache) : IWarehouseReadStore
{
    /// <summary>DI key of the uncached read store (Oracle).</summary>
    public const string SourceKey = "source";

    /// <summary>Bump when <see cref="WarehouseDto"/> or <see cref="PagedResult{T}"/> change shape (rule 3).</summary>
    public const int Version = 1;

    private static readonly string[] Tags = [WarehouseCache.Tag];

    public static string ByIdKey(Guid id) => CacheKey.For("warehouse", Version, id);

    public static string PageKey(int page, int pageSize) => CacheKey.For("warehouses", Version, $"page-{page}-size-{pageSize}");

    public Task<PagedResult<WarehouseDto>> ListAsync(string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (search is not null)
        {
            return source.ListAsync(search, page, pageSize, cancellationToken);
        }

        return cache.GetOrCreateAsync(
            PageKey(page, pageSize),
            (scopes, page, pageSize),
            static (state, token) => FromSourceAsync(state.scopes, store => store.ListAsync(null, state.page, state.pageSize, token)),
            tags: Tags,
            cancellationToken: cancellationToken).AsTask();
    }

    /// <remarks>A missing warehouse is cached as <c>null</c> too; creating one invalidates the tag.</remarks>
    public Task<WarehouseDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        cache.GetOrCreateAsync(
            ByIdKey(id),
            (scopes, id),
            static (state, token) => FromSourceAsync(state.scopes, store => store.GetByIdAsync(state.id, token)),
            tags: Tags,
            cancellationToken: cancellationToken).AsTask();

    private static async ValueTask<T> FromSourceAsync<T>(IServiceScopeFactory scopes, Func<IWarehouseReadStore, Task<T>> read)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredKeyedService<IWarehouseReadStore>(SourceKey));
    }
}
