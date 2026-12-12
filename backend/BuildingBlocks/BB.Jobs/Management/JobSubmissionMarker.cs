using Hangfire;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.Management;

/// <summary>
/// What Hangfire itself says about a submission: a hash <c>bb-jobs:submission:{id}</c> (HF_HASH) that
/// <see cref="JobSubmissionStateFilter"/> writes in the very transaction that commits the job's new state. So the marker
/// exists if and only if Hangfire accepted the action, and an interrupted dispatch is reconciled by reading it, never
/// by guessing (docs/plans/BACKGROUND-JOBS-PLAN.md §8).
/// <para>
/// The dispatching code opens a <see cref="Begin"/> scope around its Hangfire call; Hangfire applies the state
/// synchronously in that call, so the filter sees the scope (an <see cref="AsyncLocal{T}"/>).
/// </para>
/// </summary>
internal static class JobSubmissionMarker
{
    public const string RunIdField = "RunId";
    public const string StateField = "State";
    public const string BeforeField = "Before";

    /// <summary>How long Hangfire keeps a marker: far longer than any submission stays unfinished.</summary>
    public static readonly TimeSpan Expiration = TimeSpan.FromDays(30);

    private static readonly AsyncLocal<Scope?> Current = new();

    public static string Key(Guid submissionId) => $"bb-jobs:submission:{submissionId:N}";

    /// <summary>
    /// Marks the state Hangfire applies in this scope as the dispatch of <paramref name="submissionId"/>.
    /// </summary>
    /// <param name="runId">The run a retry or cancel changes (only its state change is marked); null for a new run.</param>
    /// <param name="before">The run's state the action was decided on (for the audit entry after a reconciliation).</param>
    public static IDisposable Begin(Guid submissionId, string? runId = null, string? before = null)
    {
        var previous = Current.Value;
        Current.Value = new Scope(submissionId, runId, before);
        return new Restore(previous);
    }

    /// <summary>Hangfire's record of the submission, or null when Hangfire never accepted it.</summary>
    public static Marker? Read(JobStorage storage, Guid submissionId)
    {
        using var connection = storage.GetConnection();
        var entries = connection.GetAllEntriesFromHash(Key(submissionId));
        if (entries is null || !entries.TryGetValue(RunIdField, out var runId) || string.IsNullOrEmpty(runId))
        {
            return null;
        }

        return new Marker(runId, entries.GetValueOrDefault(StateField), entries.GetValueOrDefault(BeforeField));
    }

    /// <summary>Writes the marker into <paramref name="transaction"/> when a scope is open for this job.</summary>
    internal static void Write(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        if (Current.Value is not { } scope || context.BackgroundJob is null)
        {
            return;
        }

        var jobId = context.BackgroundJob.Id;
        if (scope.RunId is not null && !string.Equals(scope.RunId, jobId, StringComparison.Ordinal))
        {
            return;
        }

        var key = Key(scope.SubmissionId);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RunIdField] = jobId,
            [StateField] = context.NewState.Name,
        };
        if (scope.Before is not null)
        {
            values[BeforeField] = scope.Before;
        }

        transaction.SetRangeInHash(key, values);
        if (transaction is JobStorageTransaction storageTransaction)
        {
            storageTransaction.ExpireHash(key, Expiration);
        }
    }

    /// <summary>Hangfire's marker of an accepted submission.</summary>
    /// <param name="RunId">The Hangfire job id: the run.</param>
    /// <param name="State">The Hangfire state the action applied.</param>
    /// <param name="Before">The run's state the action was decided on (retry and cancel).</param>
    internal sealed record Marker(string RunId, string? State, string? Before);

    private sealed record Scope(Guid SubmissionId, string? RunId, string? Before);

    private sealed class Restore(Scope? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}

/// <summary>Writes <see cref="JobSubmissionMarker"/> in Hangfire's state transaction (see there).</summary>
internal sealed class JobSubmissionStateFilter : IApplyStateFilter
{
    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction) => JobSubmissionMarker.Write(context, transaction);

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        // The new state's OnStateApplied marks it.
    }
}
