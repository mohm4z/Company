using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Sales.Application.Features.Warehouses;
using Sales.Application.Features.Warehouses.Queries;
using Sales.Infrastructure.Caching;
using ZiggyCreatures.Caching.Fusion;

namespace Sales.IntegrationTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §5: the customer form's warehouse list (Sales' copy) is cached under
/// <c>sales:warehouses</c>. A memory-only FusionCache stands in for the platform cache.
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
    public async Task The_second_read_is_a_hit()
    {
        _oracle.Rows.Add(Row("WH-RUH-01"));

        var first = await Store().ListActiveAsync(CancellationToken.None);
        var second = await Store().ListActiveAsync(CancellationToken.None);

        Assert.Equal("WH-RUH-01", Assert.Single(first).Code);
        Assert.Equal(first, second);
        Assert.Equal(1, _oracle.Reads);
    }

    [Fact]
    public async Task Invalidating_the_tag_reads_the_copy_again()
    {
        _oracle.Rows.Add(Row("WH-RUH-01"));
        await Store().ListActiveAsync(CancellationToken.None);
        _oracle.Rows.Add(Row("WH-JED-01"));

        await _provider.GetRequiredService<HybridCache>().RemoveByTagAsync(WarehouseCache.Tag);

        Assert.Equal(2, (await Store().ListActiveAsync(CancellationToken.None)).Count);
        Assert.Equal(2, _oracle.Reads);
    }

    [Fact]
    public void The_key_is_versioned()
    {
        Assert.Equal("warehouses:v1:active", CachedWarehouseReadStore.ActiveKey);
    }

    private static WarehouseDto Row(string code) =>
        new(Guid.NewGuid(), code, "Name", "Location", new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));

    private IWarehouseReadStore Store() => _provider.CreateScope().ServiceProvider.GetRequiredService<IWarehouseReadStore>();

    private sealed class CountingReadStore : IWarehouseReadStore
    {
        public List<WarehouseDto> Rows { get; } = [];

        public int Reads { get; private set; }

        public Task<IReadOnlyList<WarehouseDto>> ListActiveAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<WarehouseDto>>([.. Rows]);
        }
    }
}
