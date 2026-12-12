using Audit.Domain.AuditRecords.Enums;

namespace Audit.Application.Features.AuditRecords;

/// <summary>
/// What the caller may see (docs/plans/AUDIT-PLAN.md §9): data changes with <c>Audit.Records.View</c>, security events with
/// <c>Audit.SecurityEvents.View</c>. Every query applies it on the server, so a record of another category is never
/// returned, not even as a count.
/// </summary>
public sealed record AuditAccess(bool DataChanges, bool SecurityEvents)
{
    public static AuditAccess None { get; } = new(false, false);

    public static AuditAccess All { get; } = new(true, true);

    public IReadOnlyList<AuditCategory> Categories { get; } =
        [.. new[] { (DataChanges, AuditCategory.DataChange), (SecurityEvents, AuditCategory.Security) }.Where(c => c.Item1).Select(c => c.Item2)];

    public bool CanSee(AuditCategory category) => Categories.Contains(category);
}
