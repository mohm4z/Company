using System.Collections.Concurrent;
using System.Data.Common;
using BB.Application.Jobs;
using BB.Jobs.Definitions;
using BB.Jobs.History;
using BB.Jobs.Scheduling;

namespace BB.Jobs.Tests.Support;

/// <summary>An <see cref="IJobLock"/> that answers what the test sets.</summary>
public sealed class FakeJobLock : IJobLock
{
    public JobLockOutcome Outcome { get; set; } = JobLockOutcome.Ran;

    public List<string> Names { get; } = [];

    public async Task<JobLockOutcome> RunAsync(string jobName, TimeSpan minimumGap, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        Names.Add(jobName);
        if (Outcome != JobLockOutcome.Ran)
        {
            return Outcome;
        }

        await work(cancellationToken);
        return JobLockOutcome.Ran;
    }
}

/// <summary>Keeps the history writes in memory.</summary>
internal sealed class FakeHistoryStore : IJobHistoryStore, IJobScheduleStore
{
    public ConcurrentQueue<JobStateChange> Changes { get; } = new();

    public ConcurrentQueue<(string RunId, JobProgress Progress)> Progress { get; } = new();

    public HashSet<string> Paused { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Locks { get; } = new(StringComparer.Ordinal);

    public bool SharesHangfireDatabase => false;

    public void RecordState(JobStateChange change) => Changes.Enqueue(change);

    public void RecordState(JobStateChange change, DbConnection connection, DbTransaction transaction) => Changes.Enqueue(change);

    public JobRunRepair Repair(string runId, CommittedJob.Lookup lookup, CommittedJob? committed, DbConnection? connection, DbTransaction? transaction) =>
        JobRunRepair.Unchanged;

    public Task RecordStartAsync(string runId, string traceId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task UpdateProgressAsync(string runId, JobProgress progress, CancellationToken cancellationToken)
    {
        Progress.Enqueue((runId, progress));
        return Task.CompletedTask;
    }

    public Task<int> PurgeBatchAsync(DateTime cutoffUtc, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<IReadOnlyList<string>> StaleRunsAsync(DateTime untouchedSinceUtc, string? afterRunId, int max, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<bool> SyncAsync(string definitionId, Func<bool, Task> apply, CancellationToken cancellationToken)
    {
        var paused = Paused.Contains(definitionId);
        await apply(paused);
        return paused;
    }

    public Task<DateTime?> PausedSinceAsync(string definitionId, CancellationToken cancellationToken) =>
        Task.FromResult(Paused.Contains(definitionId) ? DateTime.MinValue : (DateTime?)null);

    public Task<IReadOnlyList<string>> FindMissingLocksAsync(IReadOnlyCollection<string> lockNames, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. lockNames.Where(n => !Locks.Contains(n))]);
}

/// <summary>Hangfire's recurring jobs as a dictionary.</summary>
internal sealed class FakeRecurringJobStore : IRecurringJobStore
{
    public Dictionary<string, JobDefinition?> Jobs { get; } = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> ListIds() => [.. Jobs.Keys];

    public void AddOrUpdate(JobDefinition definition) => Jobs[definition.Id] = definition;

    public void Remove(string recurringJobId) => Jobs.Remove(recurringJobId);
}
