using System.Collections.Concurrent;
using BB.Jobs.Definitions;
using BB.Jobs.History;
using Hangfire;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;

namespace BB.Jobs.Execution;

/// <summary>
/// Hangfire's <c>AutomaticRetry</c> with each definition's settings (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "Retries"): <c>Retries</c> attempts after
/// the first, the definition's delays, then Failed. Unknown definitions and invalid inputs are never retried. Before
/// Hangfire turns a failure into a retry, the attempt's error id and safe message are handed to
/// <see cref="JobHistoryStateFilter"/> (<see cref="JobFailureHandoff"/>). Retries are not logged again: the dispatcher logged the failure once.
/// </summary>
internal sealed class DefinitionRetryFilter(JobDefinitionRegistry registry, JobFailureHandoff failures) : IElectStateFilter, IApplyStateFilter
{
    private static readonly AutomaticRetryAttribute NoRetry = new()
    {
        Attempts = 0,
        LogEvents = false,
        OnAttemptsExceeded = AttemptsExceededAction.Fail,
    };

    private readonly ConcurrentDictionary<string, AutomaticRetryAttribute> _policies = new(StringComparer.Ordinal);

    public void OnStateElection(ElectStateContext context)
    {
        if (context.CandidateState is FailedState { Exception: { } exception }
            && context.BackgroundJob is { } backgroundJob
            && DispatcherJob.TryRead(backgroundJob.Job, out _, out _))
        {
            failures.Put(backgroundJob.Id, JobFailure.FromException(exception));
        }

        PolicyOf(context.BackgroundJob?.Job).OnStateElection(context);
    }

    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction) =>
        PolicyOf(context.BackgroundJob?.Job).OnStateApplied(context, transaction);

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction) =>
        PolicyOf(context.BackgroundJob?.Job).OnStateUnapplied(context, transaction);

    internal static AutomaticRetryAttribute PolicyFor(JobDefinition definition)
    {
        var policy = new AutomaticRetryAttribute
        {
            Attempts = definition.Retries,
            LogEvents = false,
            OnAttemptsExceeded = AttemptsExceededAction.Fail,
            ExceptOn = [typeof(UnknownJobDefinitionException), typeof(JobInputException)],
        };
        if (definition.RetryDelaysSeconds is { Count: > 0 } delays)
        {
            policy.DelaysInSeconds = [.. delays];
        }

        return policy;
    }

    private AutomaticRetryAttribute PolicyOf(Job? job) =>
        DispatcherJob.TryRead(job, out var definitionId, out _) && registry.TryGet(definitionId, out var definition)
            ? _policies.GetOrAdd(definitionId, _ => PolicyFor(definition))
            : NoRetry;
}

/// <summary>
/// Gives every new dispatcher job its operation id and trigger (job parameters), unless the creator set them: a job of
/// Hangfire's recurring scheduler is <see cref="JobTrigger.Recurring"/>, anything else <see cref="JobTrigger.Manual"/>.
/// </summary>
internal sealed class JobRunCreationFilter : IClientFilter
{
    public void OnCreating(CreatingContext context)
    {
        if (!DispatcherJob.TryRead(context.Job, out _, out _))
        {
            return;
        }

        if (!context.Parameters.ContainsKey(JobParameters.OperationId))
        {
            context.SetJobParameter(JobParameters.OperationId, Guid.NewGuid().ToString());
        }

        if (!context.Parameters.ContainsKey(JobParameters.Trigger))
        {
            var trigger = context.Parameters.ContainsKey(JobParameters.RecurringJobId) ? JobTrigger.Recurring : JobTrigger.Manual;
            context.SetJobParameter(JobParameters.Trigger, trigger.ToString());
        }
    }

    public void OnCreated(CreatedContext context)
    {
    }
}

/// <summary>
/// The filters of every Hangfire component of the worker (server, client, schedulers), held per host instead of in
/// Hangfire's static <c>GlobalJobFilters</c>: Hangfire's defaults without its global <c>AutomaticRetry</c> (10
/// attempts), and BB.Jobs' creation, retry and history filters. Attribute filters on a job's method still apply.
/// </summary>
internal sealed class PlatformJobFilterProvider : IJobFilterProvider
{
    private readonly JobFilterCollection _filters = [];
    private readonly JobFilterAttributeFilterProvider _attributes = new();

    public PlatformJobFilterProvider(JobRunCreationFilter creation, DefinitionRetryFilter retry, JobHistoryStateFilter history, Management.JobSubmissionStateFilter submissions)
    {
        _filters.Add(new CaptureCultureAttribute());
        _filters.Add(new StatisticsHistoryAttribute());
        _filters.Add(new ContinuationsSupportAttribute());
        _filters.Add(creation);
        _filters.Add(retry);
        // Marks an operator action as accepted in Hangfire's own transaction (docs/plans/BACKGROUND-JOBS-PLAN.md §8).
        _filters.Add(submissions, int.MaxValue - 1);
        // Last: it records the state the others settled on.
        _filters.Add(history, int.MaxValue);
    }

    public IEnumerable<JobFilter> GetFilters(Job job) => ((IJobFilterProvider)_filters).GetFilters(job).Concat(_attributes.GetFilters(job));
}
