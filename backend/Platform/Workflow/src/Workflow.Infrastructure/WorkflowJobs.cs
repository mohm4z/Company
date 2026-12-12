namespace Workflow.Infrastructure;

/// <summary>
/// Names of the Workflow jobs that run on one pod at a time. Each has a JOB_LOCK row, seeded by the migration that adds
/// it, and runs through <see cref="BB.Application.Jobs.IJobLock"/>. Every other worker claims its rows with a lease
/// instead, so it needs no name here (docs/plans/WORKFLOW-PLAN.md §5.11).
/// </summary>
public static class WorkflowJobs
{
    /// <summary>The daily sweep that deletes what the <c>Workflow:Retention</c> settings no longer keep.</summary>
    public const string Retention = "retention";

    /// <summary>The round that moves the cases of the running migration plans; one pod at a time.</summary>
    public const string Migrations = "migrations";
}
