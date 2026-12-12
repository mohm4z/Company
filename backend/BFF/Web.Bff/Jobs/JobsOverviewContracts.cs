namespace Web.Bff.Jobs;

/// <summary>
/// One service in <c>GET /api/jobs/overview</c>. <see cref="Summary"/> is set only when <see cref="Status"/> is
/// <see cref="JobsOverviewStatus.Ok"/>.
/// </summary>
public sealed record JobsOverviewItem(string Service, string Name, string NameAr, string Status, JobsSummary? Summary);

/// <summary>Values of <see cref="JobsOverviewItem.Status"/>.</summary>
public static class JobsOverviewStatus
{
    /// <summary>The worker answered; <see cref="JobsOverviewItem.Summary"/> holds its counts.</summary>
    public const string Ok = "ok";

    /// <summary>The worker did not answer in time, could not be reached, or answered with an error.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>
    /// The worker refused the user's token (401/403), although the gateway's permission copy let the service through
    /// (the two copies can differ for a few seconds after a role change, or the token expired meanwhile).
    /// </summary>
    public const string Forbidden = "forbidden";
}

/// <summary>
/// The worker's <c>GET /jobs/{service}/summary</c> (<c>BB.Jobs.Management.JobsSummaryDto</c>, docs/plans/BACKGROUND-JOBS-PLAN.md
/// §14 "As built (phase J5)"), as the overview passes it on. Fields the worker adds later are dropped until added here.
/// </summary>
public sealed record JobsSummary(
    string Service,
    int Running,
    int Queued,
    int Scheduled,
    int Failed,
    int SucceededLast24Hours,
    int FailedLast24Hours,
    int Servers,
    DateTime ObservedAtUtc);
