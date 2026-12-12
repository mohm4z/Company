namespace BB.Application.Caching;

/// <summary>
/// Evicts cached reads by tag (docs/plans/CACHING-REALTIME-PLAN.md §5 rule 2). Call it <b>after</b> the unit of work
/// committed, never before: an invalidation before the commit lets another request cache the old row again, and one for
/// a change that then rolls back is wasted. Projections call it after their inbox save.
/// <para>
/// Tags are <c>{service}:{entities}</c>, e.g. <c>inventory:warehouses</c>. Implemented by BB.Caching (on every pod of the
/// service through the backplane). It never throws for cache or Redis errors and is not cancellable: the change is
/// already committed, so a client that went away must not skip it. A failed invalidation is logged; staleness is then
/// bounded by the cache durations.
/// </para>
/// </summary>
public interface ICacheInvalidator
{
    /// <summary>Evicts every cached entry that carries one of <paramref name="tags"/>.</summary>
    Task InvalidateAsync(params string[] tags);
}
