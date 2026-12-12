using BB.Application.Paging;
using Inventory.Application.Features.Warehouses.Queries;
using Inventory.Application.Features.Warehouses;
using Inventory.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using ZiggyCreatures.Caching.Fusion;

namespace Inventory.IntegrationTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §5: warehouse reads by id and list pages are cached under <c>inventory:warehouses</c>;
/// searches are not. A memory-only FusionCache stands in for the platform cache (the Redis side is BB.Caching.Tests').
/// </summary>
public sealed class CachedWarehouseReadStoreTests : IDisposable
{
    private readonly CountingReadStore _oracle = new();
    private readonly ServiceProvider _provider;

    public CachedWarehouseReadStoreTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFusionCache().AsHybridCache();
        services.AddKeyedSingleton<IWarehouseReadStore>(CachedWarehouseReadStore.SourceKey, _oracle);
        services.AddScoped<IWarehouseReadStore, CachedWarehouseReadStore>();
        _provider = services.BuildServiceProvider();
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public async Task By_id_the_second_read_is_a_hit()
    {
        var id = _oracle.Add("WH-RUH-01");

        var first = await Store().GetByIdAsync(id, CancellationToken.None);
        var second = await Store().GetByIdAsync(id, CancellationToken.None);

        Assert.Equal("WH-RUH-01", first?.Code);
        Assert.Equal(first, second);
        Assert.Equal(1, _oracle.ByIdReads);
    }

    [Fact]
    public async Task A_page_without_search_is_cached_per_page_and_size()
    {
        _oracle.Add("WH-RUH-01");

        await Store().ListAsync(null, 1, 10, CancellationToken.None);
        await Store().ListAsync(null, 1, 10, CancellationToken.None);
        await Store().ListAsync(null, 2, 10, CancellationToken.None);
        await Store().ListAsync(null, 1, 20, CancellationToken.None);

        Assert.Equal(3, _oracle.ListReads);
    }

    [Fact]
    public async Task Searches_always_go_to_the_source()
    {
        _oracle.Add("WH-RUH-01");

        await Store().ListAsync("RUH", 1, 10, CancellationToken.None);
        await Store().ListAsync("RUH", 1, 10, CancellationToken.None);

        Assert.Equal(2, _oracle.ListReads);
    }

    [Fact]
    public async Task Invalidating_the_tag_drops_by_id_and_list_entries()
    {
        var id = _oracle.Add("WH-RUH-01");
        await Store().GetByIdAsync(id, CancellationToken.None);
        await Store().ListAsync(null, 1, 10, CancellationToken.None);
        _oracle.Rename(id, "WH-RUH-02");

        await _provider.GetRequiredService<HybridCache>().RemoveByTagAsync(WarehouseCache.Tag);

        Assert.Equal("WH-RUH-02", (await Store().GetByIdAsync(id, CancellationToken.None))?.Code);
        Assert.Equal("WH-RUH-02", Assert.Single((await Store().ListAsync(null, 1, 10, CancellationToken.None)).Items).Code);
        Assert.Equal(2, _oracle.ByIdReads);
        Assert.Equal(2, _oracle.ListReads);
    }

    [Fact]
    public async Task A_missing_warehouse_is_found_once_it_is_created()
    {
        var id = Guid.NewGuid();
        Assert.Null(await Store().GetByIdAsync(id, CancellationToken.None));

        _oracle.Add("WH-RUH-01", id);
        await _provider.GetRequiredService<HybridCache>().RemoveByTagAsync(WarehouseCache.Tag);

        Assert.NotNull(await Store().GetByIdAsync(id, CancellationToken.None));
    }

    [Fact]
    public void Keys_are_versioned()
    {
        var id = Guid.Parse("6f0c2b8e-1b9a-4a57-9d0e-3c1f7b5a2d41");

        Assert.Equal("warehouse:v1:6f0c2b8e1b9a4a579d0e3c1f7b5a2d41", CachedWarehouseReadStore.ByIdKey(id));
        Assert.Equal("warehouses:v1:page-2-size-10", CachedWarehouseReadStore.PageKey(2, 10));
        Assert.Equal("inventory:warehouses", WarehouseCache.Tag);
    }

    private IWarehouseReadStore Store() => _provider.CreateScope().ServiceProvider.GetRequiredService<IWarehouseReadStore>();

    private sealed class CountingReadStore : IWarehouseReadStore
    {
        private readonly Dictionary<Guid, WarehouseDto> _rows = [];

        public int ByIdReads { get; private set; }

        public int ListReads { get; private set; }

        public Guid Add(string code, Guid? id = null)
        {
            var row = new WarehouseDto(id ?? Guid.NewGuid(), code, "Name", "Location", new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc), null, 1);
            _rows[row.Id] = row;
            return row.Id;
        }

        public void Rename(Guid id, string code) => _rows[id] = _rows[id] with { Code = code };

        public Task<PagedResult<WarehouseDto>> ListAsync(string? search, int page, int pageSize, CancellationToken cancellationToken)
        {
            ListReads++;
            return Task.FromResult(new PagedResult<WarehouseDto>([.. _rows.Values], _rows.Count, page, pageSize));
        }

        public Task<WarehouseDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            ByIdReads++;
            return Task.FromResult(_rows.GetValueOrDefault(id));
        }
    }
}
