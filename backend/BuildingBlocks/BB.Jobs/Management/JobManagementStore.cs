using System.Linq.Expressions;
using Audit.Contracts.Events;
using BB.Application.Paging;
using BB.Jobs.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit.Client.Recording;

namespace BB.Jobs.Management;

/// <summary>Counts of the summary that come from JOB_RUNS.</summary>
internal sealed record JobRunCounts(int Running, int Queued, int Scheduled, int Failed, int SucceededLast24Hours, int FailedLast24Hours);

/// <summary>Filters of the runs list (already checked).</summary>
internal sealed record JobRunQuery(
    int Page,
    int PageSize,
    string? DefinitionId,
    IReadOnlyCollection<JobRunState> States,
    JobTrigger? Trigger,
    DateTime? FromUtc,
    DateTime? ToUtc);

/// <summary>An operator action for the audit log (docs/plans/BACKGROUND-JOBS-PLAN.md §11), described as a data change.</summary>
internal sealed record JobAuditEntry(string EntityType, string EntityId, string? Label, string Operation, IReadOnlyList<AuditPropertyChange> Changes);

/// <summary>The management API's access to the run history and schedules in the service's own schema.</summary>
internal interface IJobManagementStore
{
    Task<JobRunCounts> CountAsync(DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>Every JOB_SCHEDULES row by definition id.</summary>
    Task<IReadOnlyDictionary<string, JobSchedule>> SchedulesAsync(CancellationToken cancellationToken);

    /// <summary>The newest run of each of <paramref name="definitionIds"/> (a definition with no run is left out).</summary>
    Task<IReadOnlyDictionary<string, JobRun>> LastRunsAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken);

    /// <summary>One page of runs, newest first, with the total.</summary>
    Task<PagedResult<JobRun>> ListRunsAsync(JobRunQuery query, DateTime nowUtc, CancellationToken cancellationToken);

    Task<JobRun?> FindRunAsync(string runId, CancellationToken cancellationToken);

    /// <summary>The run's events, oldest first.</summary>
    Task<IReadOnlyList<JobRunEvent>> EventsAsync(string runId, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the paused flag of <paramref name="definitionId"/> and records <paramref name="audit"/> in one transaction
    /// that holds the definition's JOB_SCHEDULES row lock (<see cref="JobScheduleRows"/>): the flag is read under the
    /// lock, <paramref name="apply"/> changes Hangfire before the commit, and the row, the outbox row and (unless the
    /// commit fails) Hangfire's recurring job change together. A sync of another pod waits for the lock and then reads
    /// the new flag. Returns the flag as it was before.
    /// </summary>
    Task<bool> SetPausedAsync(
        string definitionId, bool paused, string? changedBy, DateTime nowUtc, Func<bool, JobAuditEntry> audit, Action<bool> apply, CancellationToken cancellationToken);

    /// <summary>Records an audit entry on its own (its own transaction).</summary>
    Task AuditAsync(JobAuditEntry entry, CancellationToken cancellationToken);
}

/// <summary><see cref="IJobManagementStore"/> on the service's DbContext (scoped, the request's context).</summary>
internal sealed class EfJobManagementStore<TDbContext>(TDbContext db, IServiceProvider services) : IJobManagementStore
    where TDbContext : DbContext
{
    private IQueryable<JobRun> Runs => db.Set<JobRun>().AsNoTracking();

    public async Task<JobRunCounts> CountAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        // One indexed count per figure (IX_JOB_RUNS_STATE), rather than a scan of the whole history.
        var dayAgo = nowUtc.AddHours(-24);
        var running = await Runs.CountAsync(JobRunStates.Is(JobRunState.Running, nowUtc), cancellationToken);
        var queued = await Runs.CountAsync(JobRunStates.Is(JobRunState.Queued, nowUtc), cancellationToken);
        var scheduled = await Runs.CountAsync(JobRunStates.Is(JobRunState.Scheduled, nowUtc), cancellationToken);
        var failed = await Runs.CountAsync(r => r.State == JobRunState.Failed, cancellationToken);
        var succeededDay = await Runs.CountAsync(r => r.State == JobRunState.Succeeded && r.FinishedAtUtc >= dayAgo, cancellationToken);
        var failedDay = await Runs.CountAsync(r => r.State == JobRunState.Failed && r.FinishedAtUtc >= dayAgo, cancellationToken);
        return new JobRunCounts(running, queued, scheduled, failed, succeededDay, failedDay);
    }

    public async Task<IReadOnlyDictionary<string, JobSchedule>> SchedulesAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Set<JobSchedule>().AsNoTracking().ToListAsync(cancellationToken);
        return rows.ToDictionary(s => s.DefinitionId, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, JobRun>> LastRunsAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken)
    {
        // A worker has a handful of definitions: one indexed top-1 query each (IX_JOB_RUNS_DEFINITION).
        var last = new Dictionary<string, JobRun>(StringComparer.Ordinal);
        foreach (var id in definitionIds)
        {
            var run = await Runs.Where(r => r.DefinitionId == id)
                .OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.RunId)
                .FirstOrDefaultAsync(cancellationToken);
            if (run is not null)
            {
                last[id] = run;
            }
        }

        return last;
    }

    public async Task<PagedResult<JobRun>> ListRunsAsync(JobRunQuery query, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var runs = Runs;
        if (query.DefinitionId is { } definitionId)
        {
            runs = runs.Where(r => r.DefinitionId == definitionId);
        }

        if (query.States.Count > 0)
        {
            runs = runs.Where(JobRunStates.IsAny(query.States, nowUtc));
        }

        if (query.Trigger is { } trigger)
        {
            runs = runs.Where(r => r.Trigger == trigger);
        }

        if (query.FromUtc is { } from)
        {
            runs = runs.Where(r => r.CreatedAtUtc >= from);
        }

        if (query.ToUtc is { } to)
        {
            runs = runs.Where(r => r.CreatedAtUtc < to);
        }

        var total = await runs.CountAsync(cancellationToken);
        var items = await runs
            .OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.RunId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<JobRun>(items, total, query.Page, query.PageSize);
    }

    public Task<JobRun?> FindRunAsync(string runId, CancellationToken cancellationToken) =>
        Runs.SingleOrDefaultAsync(r => r.RunId == runId, cancellationToken);

    public async Task<IReadOnlyList<JobRunEvent>> EventsAsync(string runId, CancellationToken cancellationToken) =>
        await db.Set<JobRunEvent>().AsNoTracking().Where(e => e.RunId == runId).OrderBy(e => e.Id).ToListAsync(cancellationToken);

    public async Task<bool> SetPausedAsync(
        string definitionId, bool paused, string? changedBy, DateTime nowUtc, Func<bool, JobAuditEntry> audit, Action<bool> apply, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var schedule = await JobScheduleRows.LockAsync(db, definitionId, nowUtc, cancellationToken);
        var before = schedule.Paused;
        if (before != paused)
        {
            schedule.Change(paused, changedBy, nowUtc);
        }

        Record(audit(before));
        await db.SaveChangesAsync(cancellationToken);

        // Hangfire follows the decision while the row is still locked; if this fails, nothing commits.
        apply(paused);
        await transaction.CommitAsync(cancellationToken);
        return before;
    }

    public async Task AuditAsync(JobAuditEntry entry, CancellationToken cancellationToken)
    {
        Record(entry);
        await db.SaveChangesAsync(cancellationToken);
    }

    private void Record(JobAuditEntry entry) =>
        services.GetRequiredService<AuditRecorder>().Record(db, entry.EntityType, entry.EntityId, entry.Label, entry.Operation, entry.Changes);
}

/// <summary>
/// The state the API shows, and the same rule as SQL filters. JOB_RUNS keeps <c>Scheduled</c> for a delayed run (or an
/// automatic retry) until a worker starts it, because Hangfire's delayed scheduler puts a due job straight into its queue
/// on this storage without an Enqueued state (J3 "As built"). Once its time has passed it waits for a free worker, so the
/// API shows it as <see cref="JobRunState.Queued"/>; <c>scheduledForUtc</c> still says when it was due.
/// </summary>
internal static class JobRunStates
{
    public static JobRunState Effective(JobRun run, DateTime nowUtc) =>
        run.State == JobRunState.Scheduled && run.ScheduledForUtc is { } due && due <= nowUtc ? JobRunState.Queued : run.State;

    /// <summary>Runs whose <see cref="Effective"/> state is <paramref name="state"/>.</summary>
    public static Expression<Func<JobRun, bool>> Is(JobRunState state, DateTime nowUtc) => state switch
    {
        JobRunState.Queued => r => r.State == JobRunState.Queued || (r.State == JobRunState.Scheduled && r.ScheduledForUtc <= nowUtc),
        JobRunState.Scheduled => r => r.State == JobRunState.Scheduled && (r.ScheduledForUtc == null || r.ScheduledForUtc > nowUtc),
        JobRunState.Running => r => r.State == JobRunState.Running,
        JobRunState.Succeeded => r => r.State == JobRunState.Succeeded,
        JobRunState.Skipped => r => r.State == JobRunState.Skipped,
        JobRunState.Failed => r => r.State == JobRunState.Failed,
        JobRunState.Cancelled => r => r.State == JobRunState.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown run state."),
    };

    /// <summary>
    /// Runs in any of <paramref name="states"/>: one OR of constant comparisons (no collection parameter, which Oracle's
    /// provider would send as a JSON array).
    /// </summary>
    public static Expression<Func<JobRun, bool>> IsAny(IEnumerable<JobRunState> states, DateTime nowUtc)
    {
        var run = Expression.Parameter(typeof(JobRun), "r");
        Expression? body = null;
        foreach (var state in states.Distinct())
        {
            var predicate = Is(state, nowUtc);
            var part = new Rebind(predicate.Parameters[0], run).Visit(predicate.Body);
            body = body is null ? part : Expression.OrElse(body, part);
        }

        return Expression.Lambda<Func<JobRun, bool>>(body ?? Expression.Constant(true), run);
    }

    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
