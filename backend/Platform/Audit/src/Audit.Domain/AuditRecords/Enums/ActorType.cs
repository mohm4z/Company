namespace Audit.Domain.AuditRecords.Enums;

/// <summary>Who caused an audited action.</summary>
public enum ActorType
{
    /// <summary>A signed-in (or identified) user: <see cref="ValueObjects.Actor.UserId"/> is set.</summary>
    User,

    /// <summary>The platform itself: a background job or a Kafka consumer. <see cref="ValueObjects.Actor.Name"/> names the component.</summary>
    System,

    /// <summary>Nobody identified, e.g. a sign-in attempt with a user name that does not exist.</summary>
    Anonymous,

    /// <summary>
    /// A person did it, but the event does not say who (e.g. an administrator reset a password). See docs/plans/AUDIT-PLAN.md §14.
    /// </summary>
    Unknown,
}
