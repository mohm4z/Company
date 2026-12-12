using Audit.Application.Features.AuditRecords.Queries;
using Audit.Domain.AuditRecords;
using Audit.Domain.AuditRecords.Enums;
using BB.Caching;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace Audit.Infrastructure.Caching;

/// <summary>
/// Caches the filter values (<c>/facets</c>) around the Oracle read store (docs/plans/CACHING-REALTIME-PLAN.md §5). They need
/// every distinct (category, service, entity type, action): a full scan of the largest table in the system (about
/// 0.45 s at a million records in the phase D volume check). They change rarely, so they live
/// <see cref="FacetsDuration"/> in Redis, shared by every Audit pod (before C2: in each pod's memory). Nothing invalidates
/// them: a new service or action shows up in the filter lists within that time. The records themselves are never cached.
/// <para>The source runs in its own DI scope (a factory may outlive its request).</para>
/// </summary>
internal sealed class CachedAuditRecordReadStore(
    [FromKeyedServices(CachedAuditRecordReadStore.SourceKey)] IAuditRecordReadStore source,
    IServiceScopeFactory scopes,
    HybridCache cache) : IAuditRecordReadStore
{
    /// <summary>DI key of the uncached read store (Oracle).</summary>
    public const string SourceKey = "source";

    /// <summary>Bump when <see cref="AuditFacetRow"/> changes shape (rule 3).</summary>
    public const int Version = 1;

    /// <summary>Tag on the facet entries (nothing invalidates it today; it is there for a manual or future eviction).</summary>
    public const string Tag = "audit:facets";

    public static readonly TimeSpan FacetsDuration = TimeSpan.FromMinutes(5);

    /// <summary>In Redis for <see cref="FacetsDuration"/>; each pod keeps its copy in memory for the default L1 duration at most.</summary>
    private static readonly HybridCacheEntryOptions FacetsOptions = new() { Expiration = FacetsDuration };

    private static readonly string[] Tags = [Tag];

    /// <summary>One entry per set of visible categories, e.g. <c>facets:v1:DataChange,Security</c>.</summary>
    public static string FacetsKey(IReadOnlyCollection<AuditCategory> categories) =>
        CacheKey.For("facets", Version, categories.Count == 0 ? "none" : string.Join(',', categories.Distinct().Order()));

    public Task<IReadOnlyList<AuditRecordRow>> SearchAsync(AuditSearchCriteria criteria, CancellationToken cancellationToken) =>
        source.SearchAsync(criteria, cancellationToken);

    public Task<AuditRecord?> GetByIdAsync(AuditRecordId id, IReadOnlyCollection<AuditCategory> categories, CancellationToken cancellationToken) =>
        source.GetByIdAsync(id, categories, cancellationToken);

    public Task<IReadOnlyList<AuditRecord>> GetEntityHistoryAsync(
        string service, string entityType, string entityId, IReadOnlyCollection<AuditCategory> categories, int take, CancellationToken cancellationToken) =>
        source.GetEntityHistoryAsync(service, entityType, entityId, categories, take, cancellationToken);

    public Task<IReadOnlyList<AuditFacetRow>> GetFacetRowsAsync(IReadOnlyCollection<AuditCategory> categories, CancellationToken cancellationToken) =>
        cache.GetOrCreateAsync<(IServiceScopeFactory Scopes, IReadOnlyCollection<AuditCategory> Categories), IReadOnlyList<AuditFacetRow>>(
            FacetsKey(categories),
            (scopes, categories),
            static async (state, token) =>
            {
                await using var scope = state.Scopes.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredKeyedService<IAuditRecordReadStore>(SourceKey).GetFacetRowsAsync(state.Categories, token);
            },
            FacetsOptions,
            Tags,
            cancellationToken).AsTask();
}
