using BB.Application.Paging;
using BB.Caching;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Queries;
using Sales.Application.Features.Warehouses;

namespace Sales.Infrastructure.Caching;

/// <summary>
/// Caches a customer read by id around the Oracle read store (round-3 item 4; docs/plans/CACHING-REALTIME-PLAN.md §5 rule 4:
/// by-id reads yes, paged and searched lists no, so lists go straight to the source). The entry carries the
/// customer's tag (<see cref="CustomerCache.TagFor"/>, invalidated by the update and delete handlers after commit) and
/// <see cref="WarehouseCache.Tag"/>, because the DTO shows its default warehouse's name and state.
/// </summary>
internal sealed class CachedCustomerReadStore(IServiceScopeFactory scopes, HybridCache cache, [FromKeyedServices(CachedCustomerReadStore.SourceKey)] ICustomerReadStore source)
    : ICustomerReadStore
{
    /// <summary>DI key of the uncached read store (Oracle).</summary>
    public const string SourceKey = "source";

    /// <summary>Bump when <see cref="CustomerDto"/> changes shape (rule 3).</summary>
    public const int Version = 3;

    public static string KeyFor(Guid id) => CacheKey.For("customers", Version, id);

    public Task<CursorPage<CustomerDto>> ListAsync(
        string? search, CustomerCursor? after, int pageSize, bool includeTotal, CancellationToken cancellationToken) =>
        source.ListAsync(search, after, pageSize, includeTotal, cancellationToken);

    // Not cached: a partner asking right after a revoke must see it.
    public Task<IReadOnlyList<Sales.Domain.Customers.TaxNumberStatus>> GetTaxNumberStatusesAsync(string normalizedTaxNumber, CancellationToken cancellationToken) =>
        source.GetTaxNumberStatusesAsync(normalizedTaxNumber, cancellationToken);

    public Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, Guid Id), CustomerDto?>(
            KeyFor(id),
            (scopes, id),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredKeyedService<ICustomerReadStore>(SourceKey).GetByIdAsync(state.Id, token);
            },
            tags: [CustomerCache.TagFor(id), WarehouseCache.Tag],
            cancellationToken: cancellationToken).AsTask();
}
