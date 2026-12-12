using BB.Jobs.Execution;
using Hangfire;
using Hangfire.Common;
using Hangfire.Storage.Monitoring;

namespace BB.Jobs.History;

/// <summary>One state Hangfire committed for a job, as the run history shows it.</summary>
/// <param name="ScheduledForUtc">A Scheduled state's due time.</param>
/// <param name="ServerName">A Processing state's server.</param>
internal sealed record CommittedState(JobRunState State, DateTime AtUtc, string? Reason, DateTime? ScheduledForUtc, string? ServerName);

/// <summary>
/// A job as Hangfire committed it (HF_JOB, HF_JOB_STATE, HF_JOB_PARAMETER): what <see cref="JobHistoryReconciler"/>
/// repairs the run history from (PR 9 review finding 7).
/// </summary>
/// <param name="Attempt">Hangfire's <c>Jobs.Attempt</c> parameter, written in the transaction that committed each
/// Processing state: the attempt identity a repair keeps (never counted up again).</param>
/// <param name="States">The applied states, oldest first: states the history does not map, and the Failed state an
/// automatic retry turned into a Scheduled one, are left out.</param>
internal sealed record CommittedJob(
    string DefinitionId,
    string? InputJson,
    JobTrigger Trigger,
    Guid OperationId,
    string? RequestedBy,
    DateTime CreatedAtUtc,
    int Attempt,
    IReadOnlyList<CommittedState> States)
{
    /// <summary>What Hangfire says of a job id.</summary>
    internal enum Lookup
    {
        /// <summary>Hangfire has no such job (never committed, or expired and removed).</summary>
        Missing,

        /// <summary>A job BB.Jobs cannot read (not a dispatcher job, or its type no longer loads): left alone.</summary>
        Unreadable,

        Found,
    }

    public CommittedState Current => States[^1];

    /// <summary>Reads the job's committed data through Hangfire's monitoring API.</summary>
    public static (Lookup Lookup, CommittedJob? Job) Read(JobStorage storage, string runId)
    {
        if (!long.TryParse(runId, out _))
        {
            return (Lookup.Missing, null);
        }

        var details = storage.GetMonitoringApi().JobDetails(runId);
        if (details is null)
        {
            return (Lookup.Missing, null);
        }

        var states = Applied(details.History ?? []);
        if (states.Count == 0)
        {
            // A job row without a committed state: its creation never committed (or a custom state only).
            return (details.History is { Count: > 0 } ? Lookup.Unreadable : Lookup.Missing, null);
        }

        if (!DispatcherJob.TryRead(details.Job, out var definitionId, out var inputJson))
        {
            return (Lookup.Unreadable, null);
        }

        var properties = details.Properties ?? new Dictionary<string, string>();
        var trigger = Enum.TryParse<JobTrigger>(Parameter<string>(properties, JobParameters.Trigger), out var parsed)
            ? parsed
            : Parameter<string>(properties, JobParameters.RecurringJobId) is not null ? JobTrigger.Recurring : JobTrigger.Manual;
        var job = new CommittedJob(
            definitionId,
            inputJson,
            trigger,
            Guid.TryParse(Parameter<string>(properties, JobParameters.OperationId), out var operationId) ? operationId : Guid.Empty,
            Parameter<string>(properties, JobParameters.RequestedBy),
            Utc(details.CreatedAt) ?? states[0].AtUtc,
            Parameter<int?>(properties, JobParameters.Attempt) ?? 0,
            states);
        return (Lookup.Found, job);
    }

    /// <summary>
    /// Hangfire's history (newest first) as applied run states, oldest first. A Failed state right before a Scheduled
    /// "Retry attempt …" state is the candidate an automatic retry replaced (Hangfire adds it to the history without
    /// applying it), so it is left out, as the history filter never saw it.
    /// </summary>
    internal static List<CommittedState> Applied(IEnumerable<StateHistoryDto> newestFirst)
    {
        var oldestFirst = newestFirst.Reverse().ToList();
        var states = new List<CommittedState>();
        for (var index = 0; index < oldestFirst.Count; index++)
        {
            var entry = oldestFirst[index];
            var data = entry.Data ?? new Dictionary<string, string>();
            var state = JobStateMapper.Map(entry.StateName, data.TryGetValue("Result", out var result) ? result : null);
            if (state is null)
            {
                continue;
            }

            if (state == JobRunState.Failed && index + 1 < oldestFirst.Count
                && oldestFirst[index + 1].StateName == HangfireStates.Scheduled
                && oldestFirst[index + 1].Reason?.StartsWith(JobHistoryStateFilter.RetryReasonPrefix, StringComparison.Ordinal) == true)
            {
                continue;
            }

            states.Add(new CommittedState(
                state.Value,
                DateTime.SpecifyKind(entry.CreatedAt, DateTimeKind.Utc),
                SafeReason(state.Value, entry.Reason),
                state == JobRunState.Scheduled && data.TryGetValue("EnqueueAt", out var enqueueAt) ? Utc(JobHelper.DeserializeNullableDateTime(enqueueAt)) : null,
                state == JobRunState.Running && data.TryGetValue("ServerId", out var server) ? server : null));
        }

        return states;
    }

    /// <summary>
    /// Hangfire's reason, minus anything an exception wrote: "Retry attempt 1 of 3: &lt;exception message&gt;" keeps
    /// its prefix only (the safe message and error id are in the worker's log).
    /// </summary>
    private static string? SafeReason(JobRunState state, string? reason)
    {
        if (reason is null)
        {
            return null;
        }

        if (state == JobRunState.Scheduled && reason.StartsWith(JobHistoryStateFilter.RetryReasonPrefix, StringComparison.Ordinal))
        {
            var colon = reason.IndexOf(':', StringComparison.Ordinal);
            return colon > 0 ? reason[..colon] : reason;
        }

        return state == JobRunState.Failed ? JobHistoryReconciler.FailedReason : reason;
    }

    private static T? Parameter<T>(IDictionary<string, string> properties, string name)
    {
        if (!properties.TryGetValue(name, out var value) || value is null)
        {
            return default;
        }

        try
        {
            return SerializationHelper.Deserialize<T>(value, SerializationOption.User);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return default;
        }
    }

    private static DateTime? Utc(DateTime? value) => value is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null;
}
