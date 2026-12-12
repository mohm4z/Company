using Audit.Domain.RetentionPolicies;

namespace Audit.Infrastructure.BackgroundJobs;

/// <summary>
/// Configuration of the retention job (<c>Audit:Retention</c>, docs/plans/AUDIT-PLAN.md §11). Production keeps the defaults:
/// records are kept 730 days and the job runs once a day; Development runs it every minute so the demo is quick.
/// </summary>
public sealed class AuditRetentionOptions
{
    public const string SectionName = "Audit:Retention";

    /// <summary>Records older than this many days are deleted. At least 1.</summary>
    public int Days { get; set; } = RetentionPolicy.DefaultDays;

    /// <summary>Time between two runs; the first run is at startup. At least one minute.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Records deleted per statement, so a run never holds a long lock. 1 to 100,000.</summary>
    public int BatchSize { get; set; } = 5_000;

    /// <summary>False turns the job off (for example while an export is being checked).</summary>
    public bool Enabled { get; set; } = true;

    internal bool IsValid() =>
        Days >= 1 && Interval >= TimeSpan.FromMinutes(1) && BatchSize is >= 1 and <= 100_000;
}
