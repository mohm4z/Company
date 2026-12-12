using Audit.Domain.AuditRecords.Enums;
using Audit.Domain.AuditRecords.ValueObjects;
using BB.Domain;

namespace Audit.Domain.AuditRecords;

/// <summary>
/// Aggregate Root: one audited action, append-only (docs/plans/AUDIT-PLAN.md §4). It answers who (<see cref="Actor"/>), when
/// (<see cref="OccurredAtUtc"/>), in which service, about which record (<see cref="Entity"/>), what happened
/// (<see cref="Action"/>), what changed (<see cref="Changes"/>, data changes) or the facts of a security event
/// (<see cref="Details"/>), and in which request (<see cref="CorrelationId"/>). Nothing changes after it is made.
/// </summary>
public sealed class AuditRecord : AggregateRoot<AuditRecordId>
{
    public const int ServiceMaxLength = 50;
    public const int ActionMaxLength = 100;
    public const int CorrelationIdMaxLength = 100;
    public const int DetailValueMaxLength = 500;

    private AuditRecord(
        AuditRecordId id,
        AuditCategory category,
        string service,
        string action,
        EntityReference entity,
        Actor actor,
        string? correlationId,
        IReadOnlyList<PropertyChange> changes,
        IReadOnlyDictionary<string, string?> details,
        DateTime occurredAtUtc,
        DateTime receivedAtUtc)
        : base(id)
    {
        Category = category;
        Service = AuditText.Cut(service, ServiceMaxLength)!;
        Action = AuditText.Cut(action, ActionMaxLength)!;
        Entity = entity;
        Actor = actor;
        CorrelationId = AuditText.Cut(correlationId, CorrelationIdMaxLength);
        Changes = changes;
        Details = details;
        OccurredAtUtc = occurredAtUtc;
        ReceivedAtUtc = receivedAtUtc;
    }

    // EF Core
    private AuditRecord()
        : base(default)
    {
        Service = string.Empty;
        Action = string.Empty;
        Entity = null!;
        Actor = null!;
        Changes = [];
        Details = new Dictionary<string, string?>();
    }

    public AuditCategory Category { get; private init; }

    /// <summary>Service where it happened: <c>Sales</c>, <c>Inventory</c>, <c>Authorization</c>, <c>Identity</c>, ...</summary>
    public string Service { get; private init; }

    /// <summary><c>Created</c> / <c>Updated</c> / <c>Deleted</c>, or the security event name (<c>SignInFailed</c>, ...).</summary>
    public string Action { get; private init; }

    public EntityReference Entity { get; private init; }

    public Actor Actor { get; private init; }

    /// <summary>Trace id of the request: every change made by one request shares it. Null when unknown.</summary>
    public string? CorrelationId { get; private init; }

    /// <summary>Data changes: property old → new. Empty for security events.</summary>
    public IReadOnlyList<PropertyChange> Changes { get; private init; }

    /// <summary>Security events: their facts (reason, session id, locked until, ...). Empty for data changes.</summary>
    public IReadOnlyDictionary<string, string?> Details { get; private init; }

    /// <summary>When it happened in the source service (UTC).</summary>
    public DateTime OccurredAtUtc { get; private init; }

    /// <summary>When the Audit service stored it (UTC).</summary>
    public DateTime ReceivedAtUtc { get; private init; }

    /// <summary>A security event from Identity. <paramref name="subject"/> is the user it is about.</summary>
    public static AuditRecord RecordSecurityEvent(
        string service,
        string action,
        EntityReference subject,
        Actor actor,
        IReadOnlyDictionary<string, string?> details,
        DateTime occurredAtUtc,
        DateTime receivedAtUtc,
        string? correlationId = null) =>
        new(AuditRecordId.New(), AuditCategory.Security, service, action, subject, actor, correlationId, [],
            details.ToDictionary(d => d.Key, d => AuditText.Cut(d.Value, DetailValueMaxLength)), occurredAtUtc, receivedAtUtc);

    /// <summary>A create, update or delete of an entity in a service, with its property changes (phase B).</summary>
    public static AuditRecord RecordDataChange(
        AuditRecordId id,
        string service,
        AuditOperation operation,
        EntityReference entity,
        Actor actor,
        IReadOnlyList<PropertyChange> changes,
        DateTime occurredAtUtc,
        DateTime receivedAtUtc,
        string? correlationId = null) =>
        new(id, AuditCategory.DataChange, service, operation.ToString(), entity, actor, correlationId, [.. changes],
            new Dictionary<string, string?>(), occurredAtUtc, receivedAtUtc);
}
