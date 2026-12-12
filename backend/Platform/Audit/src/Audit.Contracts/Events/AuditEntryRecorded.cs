namespace Audit.Contracts.Events;

/// <summary>
/// Integration event: a service saved a change of an audited entity (docs/plans/AUDIT-PLAN.md §6). Written to the service's
/// outbox in the same transaction as the change, so it exists if and only if the change was committed. One event per
/// aggregate and save: the changes of its owned types and child entities are in <see cref="Changes"/>.
/// </summary>
/// <param name="EntryId">Unique id of this entry; Audit stores the record under this id.</param>
/// <param name="Service">Service that saved the change: <c>Sales</c>, <c>Inventory</c>, <c>Authorization</c>, <c>Identity</c>.</param>
/// <param name="EntityType">Entity (aggregate) type name, e.g. <c>Customer</c>.</param>
/// <param name="EntityId">The entity's key as stored (a GUID for our aggregates).</param>
/// <param name="EntityLabel">Readable name of the entity at that moment (a customer's name), when it has one.</param>
/// <param name="Operation"><see cref="AuditOperations.Created"/>, <see cref="AuditOperations.Updated"/> or <see cref="AuditOperations.Deleted"/>.</param>
/// <param name="Changes">Property old → new, as invariant strings (null = no value).</param>
/// <param name="Actor">Who made the change.</param>
/// <param name="CorrelationId">Trace id of the request; every change of one request shares it. Null when there is none.</param>
/// <param name="OccurredAtUtc">When the change was saved (UTC).</param>
public sealed record AuditEntryRecorded(
    Guid EntryId,
    string Service,
    string EntityType,
    string EntityId,
    string? EntityLabel,
    string Operation,
    IReadOnlyList<AuditPropertyChange> Changes,
    AuditActor Actor,
    string? CorrelationId,
    DateTime OccurredAtUtc)
{
    /// <summary>Kafka key of an entry: <c>{Service}/{EntityType}/{EntityId}</c>.</summary>
    public static string MessageKey(string service, string entityType, string entityId) => $"{service}/{entityType}/{entityId}";
}

/// <summary>Values of <see cref="AuditEntryRecorded.Operation"/>.</summary>
public static class AuditOperations
{
    public const string Created = nameof(Created);
    public const string Updated = nameof(Updated);
    public const string Deleted = nameof(Deleted);
}
