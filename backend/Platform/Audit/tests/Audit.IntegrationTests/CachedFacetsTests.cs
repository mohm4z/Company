using Audit.Application.Features.AuditRecords.Queries;
using Audit.Domain.AuditRecords;
using Audit.Domain.AuditRecords.Enums;
using Audit.Infrastructure.Caching;
using Microsoft.Extensions.DependencyInjection;
using ZiggyCreatures.Caching.Fusion;

namespace Audit.IntegrationTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §5: the filter values (<c>/facets</c>) moved from each pod's <c>IMemoryCache</c> to the
/// platform cache (5 minutes, shared through Redis); the records themselves are never cached.
/// </summary>
public sealed class CachedFacetsTests : IDisposable
{
    private readonly CountingReadStore _oracle = new();
    private readonly ServiceProvider _provider;

    public CachedFacetsTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFusionCache().AsHybridCache();
        services.AddKeyedSingleton<IAuditRecordReadStore>(CachedAuditRecordReadStore.SourceKey, _oracle);
        services.AddScoped<IAuditRecordReadStore, CachedAuditRecordReadStore>();
        _provider = services.BuildServiceProvider();
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public async Task Facets_are_read_once_per_set_of_categories()
    {
        await Store().GetFacetRowsAsync([AuditCategory.DataChange], CancellationToken.None);
        await Store().GetFacetRowsAsync([AuditCategory.DataChange], CancellationToken.None);
        await Store().GetFacetRowsAsync([AuditCategory.Security, AuditCategory.DataChange], CancellationToken.None);
        var both = await Store().GetFacetRowsAsync([AuditCategory.DataChange, AuditCategory.Security], CancellationToken.None);

        Assert.Equal(2, _oracle.FacetReads);
        Assert.Equal(2, both.Count);
    }

    [Fact]
    public async Task Records_are_never_cached()
    {
        var criteria = new AuditSearchCriteria([AuditCategory.DataChange], null, null, null, null, null, null, null, null, null, null, 10);

        await Store().SearchAsync(criteria, CancellationToken.None);
        await Store().SearchAsync(criteria, CancellationToken.None);
        await Store().GetEntityHistoryAsync("Inventory", "Warehouse", "1", [AuditCategory.DataChange], 10, CancellationToken.None);
        await Store().GetEntityHistoryAsync("Inventory", "Warehouse", "1", [AuditCategory.DataChange], 10, CancellationToken.None);

        Assert.Equal(4, _oracle.RecordReads);
    }

    [Fact]
    public void The_key_is_versioned_and_the_duration_is_five_minutes()
    {
        Assert.Equal("facets:v1:DataChange,Security", CachedAuditRecordReadStore.FacetsKey([AuditCategory.Security, AuditCategory.DataChange]));
        Assert.Equal("facets:v1:none", CachedAuditRecordReadStore.FacetsKey([]));
        Assert.Equal(TimeSpan.FromMinutes(5), CachedAuditRecordReadStore.FacetsDuration);
    }

    private IAuditRecordReadStore Store() => _provider.CreateScope().ServiceProvider.GetRequiredService<IAuditRecordReadStore>();

    private sealed class CountingReadStore : IAuditRecordReadStore
    {
        public int FacetReads { get; private set; }

        public int RecordReads { get; private set; }

        public Task<IReadOnlyList<AuditRecordRow>> SearchAsync(AuditSearchCriteria criteria, CancellationToken cancellationToken)
        {
            RecordReads++;
            return Task.FromResult<IReadOnlyList<AuditRecordRow>>([]);
        }

        public Task<AuditRecord?> GetByIdAsync(AuditRecordId id, IReadOnlyCollection<AuditCategory> categories, CancellationToken cancellationToken)
        {
            RecordReads++;
            return Task.FromResult<AuditRecord?>(null);
        }

        public Task<IReadOnlyList<AuditRecord>> GetEntityHistoryAsync(
            string service, string entityType, string entityId, IReadOnlyCollection<AuditCategory> categories, int take, CancellationToken cancellationToken)
        {
            RecordReads++;
            return Task.FromResult<IReadOnlyList<AuditRecord>>([]);
        }

        public Task<IReadOnlyList<AuditFacetRow>> GetFacetRowsAsync(IReadOnlyCollection<AuditCategory> categories, CancellationToken cancellationToken)
        {
            FacetReads++;
            return Task.FromResult<IReadOnlyList<AuditFacetRow>>(
                [.. categories.Select(category => new AuditFacetRow(category, "Inventory", "Warehouse", "Created"))]);
        }
    }
}
