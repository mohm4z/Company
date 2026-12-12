using System.Data.Common;
using BB.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BB.Jobs.History;

/// <summary>A run's progress as the job last reported it.</summary>
/// <param name="Step">What the job is doing (<c>outbox</c>), at most 100 characters; optional.</param>
/// <param name="Done">Items done so far.</param>
/// <param name="Total">All items, when the job knows it.</param>
/// <param name="AtUtc">When it was reported.</param>
public sealed record JobProgress(string? Step, long Done, long? Total, DateTime AtUtc);

/// <summary>One state change of a run, as <see cref="JobHistoryStateFilter"/> saw it.</summary>
internal sealed record JobStateChange(
    string RunId,
    string DefinitionId,
    JobTrigger Trigger,
    Guid OperationId,
    string? InputJson,
    string? RequestedBy,
    DateTime CreatedAtUtc,
    JobRunState State,
    DateTime AtUtc,
    string? Reason,
    int? Attempt = null,
    DateTime? ScheduledForUtc = null,
    string? ServerName = null,
    string? ErrorId = null,
    string? ErrorMessage = null,
    string? ErrorCode = null);

/// <summary>What a repair of one run did.</summary>
internal enum JobRunRepair
{
    /// <summary>The history already matched Hangfire (or Hangfire's job cannot be read): nothing written.</summary>
    Unchanged,

    /// <summary>The run was brought to Hangfire's committed state (or recorded, when it had no row).</summary>
    Repaired,

    /// <summary>An unfinished run Hangfire has no job for: deleted with its events (it is not a run).</summary>
    Deleted,
}

/// <summary>Writes of the run history (JOB_RUNS, JOB_RUN_EVENTS).</summary>
internal interface IJobHistoryStore
{
    /// <summary>
    /// True when the history lives in Hangfire's database, so <see cref="RecordState(JobStateChange, DbConnection, DbTransaction)"/>
    /// can write it in Hangfire's own transaction.
    /// </summary>
    bool SharesHangfireDatabase { get; }

    /// <summary>Creates the run at its first state, updates it after, and adds one event, in a transaction of its own.</summary>
    void RecordState(JobStateChange change);

    /// <summary>The same, in the caller's open transaction (Hangfire's commit, docs/plans/BACKGROUND-JOBS-PLAN.md §7).</summary>
    void RecordState(JobStateChange change, DbConnection connection, DbTransaction transaction);

    /// <summary>
    /// Brings the run's row and events in line with the job Hangfire committed (<paramref name="committed"/>), in the
    /// caller's transaction, or in one of its own when <paramref name="connection"/> is null. An unfinished run whose
    /// job Hangfire does not have (<paramref name="lookup"/> Missing) is deleted.
    /// </summary>
    JobRunRepair Repair(string runId, CommittedJob.Lookup lookup, CommittedJob? committed, DbConnection? connection, DbTransaction? transaction);

    /// <summary>The trace of the attempt that just started.</summary>
    Task RecordStartAsync(string runId, string traceId, CancellationToken cancellationToken);

    Task UpdateProgressAsync(string runId, JobProgress progress, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes up to about <paramref name="batchSize"/> finished runs (Succeeded, Skipped, Failed, Cancelled) that finished
    /// before <paramref name="cutoffUtc"/>, with their events, in one transaction. Returns the runs deleted. Unfinished
    /// runs are never deleted here (PR 9 review finding 3): <see cref="StaleRunsAsync"/> hands them to the reconciler.
    /// </summary>
    Task<int> PurgeBatchAsync(DateTime cutoffUtc, int batchSize, CancellationToken cancellationToken);

    /// <summary>
    /// Ids of unfinished runs (Scheduled, Queued, Running) untouched since <paramref name="untouchedSinceUtc"/>, after
    /// <paramref name="afterRunId"/> in run id order: the runs the purge reconciles with Hangfire before anything is
    /// deleted (a run scheduled months ahead is one of them, and stays).
    /// </summary>
    Task<IReadOnlyList<string>> StaleRunsAsync(DateTime untouchedSinceUtc, string? afterRunId, int max, CancellationToken cancellationToken);
}

/// <summary>JOB_SCHEDULES and JOB_LOCK for the recurring-job registration and the dispatcher.</summary>
internal interface IJobScheduleStore
{
    /// <summary>
    /// Locks the definition's JOB_SCHEDULES row (<see cref="JobScheduleRows"/>) in a transaction of its own, reads its
    /// paused flag under the lock, runs <paramref name="apply"/> with it (Hangfire follows the stored decision) and
    /// commits. Returns the flag.
    /// </summary>
    Task<bool> SyncAsync(string definitionId, Func<bool, Task> apply, CancellationToken cancellationToken);

    /// <summary>When the definition was paused, if it is paused now (no row: not paused).</summary>
    Task<DateTime?> PausedSinceAsync(string definitionId, CancellationToken cancellationToken);

    /// <summary>The names among <paramref name="lockNames"/> that have no JOB_LOCK row (all of them without the table).</summary>
    Task<IReadOnlyList<string>> FindMissingLocksAsync(IReadOnlyCollection<string> lockNames, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IJobHistoryStore"/> and <see cref="IJobScheduleStore"/> on the service's DbContext, whose model applies
/// <see cref="JobHistoryModelBuilderExtensions.ApplyJobHistory"/>. Each call uses a DbContext of its own; a write in a
/// caller's transaction puts that DbContext on the caller's connection.
/// </summary>
internal sealed class EfJobStore<TDbContext>(IServiceScopeFactory scopeFactory, TimeProvider timeProvider) : IJobHistoryStore, IJobScheduleStore
    where TDbContext : DbContext
{
    private bool? _sharesHangfireDatabase;

    public bool SharesHangfireDatabase => _sharesHangfireDatabase ??= InScope(null, null, db => db.Database.ProviderName?.Contains("Oracle", StringComparison.OrdinalIgnoreCase) == true);

    public void RecordState(JobStateChange change) => InScope(null, null, db => Record(db, change));

    public void RecordState(JobStateChange change, DbConnection connection, DbTransaction transaction) =>
        InScope(connection, transaction, db => Record(db, change));

    public JobRunRepair Repair(string runId, CommittedJob.Lookup lookup, CommittedJob? committed, DbConnection? connection, DbTransaction? transaction) =>
        InScope(connection, transaction, db => Repair(db, runId, lookup, committed));

    public async Task RecordStartAsync(string runId, string traceId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await db.Set<JobRun>().Where(r => r.RunId == runId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.TraceId, traceId), cancellationToken);
    }

    public async Task UpdateProgressAsync(string runId, JobProgress progress, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var step = JobRun.Cut(progress.Step, JobRunConfiguration.ProgressStepMaxLength);
        await db.Set<JobRun>().Where(r => r.RunId == runId).ExecuteUpdateAsync(
            set => set
                .SetProperty(r => r.ProgressStep, step)
                .SetProperty(r => r.ProgressDone, progress.Done)
                .SetProperty(r => r.ProgressTotal, progress.Total)
                .SetProperty(r => r.ProgressAtUtc, progress.AtUtc),
            cancellationToken);
    }

    public async Task<int> PurgeBatchAsync(DateTime cutoffUtc, int batchSize, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        // The batch ends at the creation time of the batchSize-th oldest candidate (no IN list of ids: Oracle caps them
        // at 1,000). Runs created at that same instant go too, so a batch can be a little larger.
        var batchEnd = await Finished(db.Set<JobRun>(), cutoffUtc)
            .OrderBy(r => r.CreatedAtUtc)
            .Select(r => (DateTime?)r.CreatedAtUtc)
            .Skip(batchSize - 1)
            .FirstOrDefaultAsync(cancellationToken)
            ?? cutoffUtc;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var runs = Finished(db.Set<JobRun>(), cutoffUtc).Where(r => r.CreatedAtUtc <= batchEnd);
        await db.Set<JobRunEvent>()
            .Where(e => runs.Any(r => r.RunId == e.RunId))
            .ExecuteDeleteAsync(cancellationToken);
        var deleted = await runs.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    public async Task<IReadOnlyList<string>> StaleRunsAsync(DateTime untouchedSinceUtc, string? afterRunId, int max, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var runs = db.Set<JobRun>().AsNoTracking().Where(r =>
            (r.State == JobRunState.Scheduled || r.State == JobRunState.Queued || r.State == JobRunState.Running)
            && r.UpdatedAtUtc < untouchedSinceUtc);
        if (afterRunId is not null)
        {
            runs = runs.Where(r => string.Compare(r.RunId, afterRunId) > 0);
        }

        return await runs.OrderBy(r => r.RunId).Select(r => r.RunId).Take(max).ToListAsync(cancellationToken);
    }

    public async Task<bool> SyncAsync(string definitionId, Func<bool, Task> apply, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var schedule = await JobScheduleRows.LockAsync(db, definitionId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await apply(schedule.Paused);
        await transaction.CommitAsync(cancellationToken);
        return schedule.Paused;
    }

    public async Task<DateTime?> PausedSinceAsync(string definitionId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        return await db.Set<JobSchedule>().AsNoTracking()
            .Where(s => s.DefinitionId == definitionId && s.Paused)
            .Select(s => (DateTime?)s.ChangedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> FindMissingLocksAsync(IReadOnlyCollection<string> lockNames, CancellationToken cancellationToken)
    {
        if (lockNames.Count == 0)
        {
            return [];
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        if (db.Model.FindEntityType(typeof(JobLock)) is null)
        {
            return [.. lockNames];
        }

        var present = await db.Set<JobLock>().AsNoTracking().Select(l => l.Name).ToListAsync(cancellationToken);
        return [.. lockNames.Except(present, StringComparer.Ordinal)];
    }

    private void Record(TDbContext db, JobStateChange change)
    {
        var run = db.Set<JobRun>().SingleOrDefault(r => r.RunId == change.RunId);
        if (run is null)
        {
            run = JobRun.Create(change);
            db.Add(run);
        }

        run.Apply(change, timeProvider.GetUtcNow().UtcDateTime);
        db.Add(new JobRunEvent(change.RunId, change.AtUtc, change.State, run.Attempt, change.Reason, change.ErrorId));
        db.SaveChanges();
    }

    /// <summary>
    /// The repair of one run (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "History and Hangfire"):
    /// <list type="bullet">
    /// <item>Hangfire has no job: an unfinished run is deleted with its events; a finished one stays (Hangfire expired
    /// its job; retention deletes the row later).</item>
    /// <item>The row already has Hangfire's current state and attempt: nothing.</item>
    /// <item>Otherwise the row takes Hangfire's current state and its <c>Jobs.Attempt</c>; when a committed attempt has no
    /// Running event, the events are rebuilt from Hangfire's committed states (keeping the safe reason and error id of
    /// the events that match, in order), else the current state's event is added.</item>
    /// </list>
    /// </summary>
    private JobRunRepair Repair(TDbContext db, string runId, CommittedJob.Lookup lookup, CommittedJob? committed)
    {
        var run = db.Set<JobRun>().SingleOrDefault(r => r.RunId == runId);
        if (committed is null)
        {
            if (lookup != CommittedJob.Lookup.Missing || run is null || JobRun.IsFinished(run.State))
            {
                return JobRunRepair.Unchanged;
            }

            db.RemoveRange(db.Set<JobRunEvent>().Where(e => e.RunId == runId).ToList());
            db.Remove(run);
            db.SaveChanges();
            return JobRunRepair.Deleted;
        }

        var current = committed.Current;
        if (run is not null && run.State == current.State && run.Attempt == committed.Attempt)
        {
            return JobRunRepair.Unchanged;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var change = new JobStateChange(
            runId, committed.DefinitionId, committed.Trigger, committed.OperationId, committed.InputJson, committed.RequestedBy,
            committed.CreatedAtUtc, current.State, current.AtUtc, current.Reason, committed.Attempt, current.ScheduledForUtc, current.ServerName,
            ErrorMessage: current.State == JobRunState.Failed ? JobHistoryReconciler.FailedReason : null);
        if (run is null)
        {
            run = JobRun.Create(change);
            db.Add(run);
        }

        var lastStart = committed.States.LastOrDefault(s => s.State == JobRunState.Running);
        run.Repair(change, committed.Attempt, lastStart?.AtUtc, lastStart?.ServerName ?? run.ServerName, now);

        var events = db.Set<JobRunEvent>().Where(e => e.RunId == runId).OrderBy(e => e.Id).ToList();
        var started = events.Where(e => e.State == JobRunState.Running).Select(e => e.Attempt).ToHashSet();
        if (Enumerable.Range(1, Math.Max(committed.Attempt, 0)).Any(attempt => !started.Contains(attempt)))
        {
            db.RemoveRange(events);
            db.AddRange(Rebuild(runId, committed.States, events));
        }
        else if (events.LastOrDefault() is not { } last || last.State != current.State || last.Attempt != committed.Attempt)
        {
            db.Add(new JobRunEvent(runId, current.AtUtc, current.State, committed.Attempt, current.Reason, null));
        }

        db.SaveChanges();
        return JobRunRepair.Repaired;
    }

    /// <summary>The events of the committed states, in order, reusing reason and error id of the recorded ones that match.</summary>
    private static List<JobRunEvent> Rebuild(string runId, IReadOnlyList<CommittedState> states, List<JobRunEvent> recorded)
    {
        var rebuilt = new List<JobRunEvent>(states.Count);
        var attempt = 0;
        var next = 0;
        foreach (var state in states)
        {
            if (state.State == JobRunState.Running)
            {
                attempt++;
            }

            var match = recorded.FindIndex(next, e => e.State == state.State && e.Attempt == attempt);
            if (match >= 0)
            {
                next = match + 1;
                var known = recorded[match];
                rebuilt.Add(new JobRunEvent(runId, known.AtUtc, known.State, known.Attempt, known.Reason, known.ErrorId));
            }
            else
            {
                rebuilt.Add(new JobRunEvent(runId, state.AtUtc, state.State, attempt, state.Reason, null));
            }
        }

        return rebuilt;
    }

    private T InScope<T>(DbConnection? connection, DbTransaction? transaction, Func<TDbContext, T> work)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        if (connection is not null)
        {
            // Hangfire's commit: the same database, its connection and transaction (the context does not own them).
            db.Database.SetDbConnection(connection, contextOwnsConnection: false);
            db.Database.UseTransaction(transaction);
        }

        return work(db);
    }

    private void InScope(DbConnection? connection, DbTransaction? transaction, Action<TDbContext> work) =>
        InScope(connection, transaction, db =>
        {
            work(db);
            return true;
        });

    /// <summary>
    /// Finished before the cutoff. A finished run always has FINISHED_AT_UTC (and was created before it), so the extra
    /// creation-time bound changes nothing but lets Oracle use IX_JOB_RUNS_STATE (STATE, CREATED_AT_UTC). The states are
    /// constants in the SQL (no collection parameter).
    /// </summary>
    private static IQueryable<JobRun> Finished(IQueryable<JobRun> runs, DateTime cutoffUtc) =>
        runs.Where(r => (r.State == JobRunState.Succeeded || r.State == JobRunState.Skipped || r.State == JobRunState.Failed
                || r.State == JobRunState.Cancelled)
            && r.CreatedAtUtc < cutoffUtc
            && (r.FinishedAtUtc ?? r.UpdatedAtUtc) < cutoffUtc);
}
