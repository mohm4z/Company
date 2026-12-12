using BB.Application.Paging;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Queries;
using Sales.Application.Features.Warehouses;
using Sales.Infrastructure.Caching;
using ZiggyCreatures.Caching.Fusion;

namespace Sales.IntegrationTests;

/// <summary>
/// Round-3 item 4: a customer read by id is cached under its own tag and the warehouse tag; lists are never cached.
/// A memory-only FusionCache stands in for the platform cache.
/// </summary>
public sealed class CachedCustomerReadStoreTests : IDisposable
{
    private readonly CountingReadStore _oracle = new();
    private readonly ServiceProvider _provider;

    public CachedCustomerReadStoreTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFusionCache().AsHybridCache();
        services.AddKeyedSingleton<ICustomerReadStore>(CachedCustomerReadStore.SourceKey, _oracle);
        services.AddScoped<ICustomerReadStore, CachedCustomerReadStore>();
        _provider = services.BuildServiceProvider();
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public async Task The_second_read_of_a_customer_is_a_hit()
    {
        var id = _oracle.Add("Mona");

        var first = await Store().GetByIdAsync(id, default);
        var second = await Store().GetByIdAsync(id, default);

        Assert.Equal("Mona", first!.Name);
        Assert.Equal(first, second);
        Assert.Equal(1, _oracle.ByIdReads);
    }

    [Fact]
    public async Task Invalidating_the_customer_reads_it_again_and_leaves_the_others_cached()
    {
        var mona = _oracle.Add("Mona");
        var omar = _oracle.Add("Omar");
        await Store().GetByIdAsync(mona, default);
        await Store().GetByIdAsync(omar, default);
        _oracle.Rename(mona, "Mona A.");

        await _provider.GetRequiredService<HybridCache>().RemoveByTagAsync(CustomerCache.TagFor(mona));

        Assert.Equal("Mona A.", (await Store().GetByIdAsync(mona, default))!.Name);
        await Store().GetByIdAsync(omar, default);
        Assert.Equal(3, _oracle.ByIdReads);
    }

    [Fact]
    public async Task A_warehouse_change_reads_the_customers_again()
    {
        var id = _oracle.Add("Mona");
        await Store().GetByIdAsync(id, default);

        await _provider.GetRequiredService<HybridCache>().RemoveByTagAsync(WarehouseCache.Tag);
        await Store().GetByIdAsync(id, default);

        Assert.Equal(2, _oracle.ByIdReads);
    }

    [Fact]
    public async Task Lists_are_not_cached()
    {
        _oracle.Add("Mona");

        await Store().ListAsync(null, null, 10, includeTotal: false, default);
        await Store().ListAsync(null, null, 10, includeTotal: false, default);

        Assert.Equal(2, _oracle.ListReads);
    }

    [Fact]
    public void The_key_is_versioned()
    {
        var id = Guid.Parse("0c0ffee0-0000-4000-8000-000000000001");
        Assert.Equal("customers:v3:0c0ffee000004000800000000000000" + "1", CachedCustomerReadStore.KeyFor(id));
    }

    private ICustomerReadStore Store() => _provider.CreateScope().ServiceProvider.GetRequiredService<ICustomerReadStore>();

    private sealed class CountingReadStore : ICustomerReadStore
    {
        private readonly Dictionary<Guid, CustomerDto> _rows = [];

        public int ByIdReads { get; private set; }

        public int ListReads { get; private set; }

        public Guid Add(string name)
        {
            var id = Guid.NewGuid();
            _rows[id] = new CustomerDto(id, name, $"{name}@example.com".ToLowerInvariant(), "+966 1", null, null, null,
                new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc), null, null, null, null, null, null, 1);
            return id;
        }

        public void Rename(Guid id, string name) => _rows[id] = _rows[id] with { Name = name };

        public Task<CursorPage<CustomerDto>> ListAsync(string? search, CustomerCursor? after, int pageSize, bool includeTotal, CancellationToken cancellationToken)
        {
            ListReads++;
            return Task.FromResult(new CursorPage<CustomerDto>([.. _rows.Values], null, null));
        }

        public Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            ByIdReads++;
            return Task.FromResult(_rows.GetValueOrDefault(id));
        }

        public Task<IReadOnlyList<Sales.Domain.Customers.TaxNumberStatus>> GetTaxNumberStatusesAsync(string normalizedTaxNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Sales.Domain.Customers.TaxNumberStatus>>([]);
    }
}
