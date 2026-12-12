namespace Audit.Domain.RetentionPolicies;

/// <summary>
/// How long audit records are kept (docs/plans/AUDIT-PLAN.md §11, decision A8): records that happened before
/// <see cref="CutoffFor"/> are deleted by the retention job, the only delete of audit records (A6).
/// </summary>
public sealed record RetentionPolicy
{
    /// <summary>Two years.</summary>
    public const int DefaultDays = 730;

    private RetentionPolicy(int days) => Days = days;

    public int Days { get; }

    public static RetentionPolicy Default { get; } = new(DefaultDays);

    public static RetentionPolicy ForDays(int days) =>
        days >= 1 ? new RetentionPolicy(days) : throw new ArgumentOutOfRangeException(nameof(days), days, "Audit records are kept at least one day.");

    /// <summary>Records that happened strictly before this time are expired.</summary>
    public DateTime CutoffFor(DateTime utcNow) => utcNow.AddDays(-Days);

    public bool IsExpired(DateTime occurredAtUtc, DateTime utcNow) => occurredAtUtc < CutoffFor(utcNow);
}
