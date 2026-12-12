namespace Audit.Domain.AuditRecords.Enums;

/// <summary>The two kinds of audit record (docs/plans/AUDIT-PLAN.md, decision A2). Each is visible with its own permission.</summary>
public enum AuditCategory
{
    /// <summary>A business entity was created, changed or deleted in a service.</summary>
    DataChange,

    /// <summary>A sign-in, failed sign-in, lockout, password change or ended session (from Identity).</summary>
    Security,
}
