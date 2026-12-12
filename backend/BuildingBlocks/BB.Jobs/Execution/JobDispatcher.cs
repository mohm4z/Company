using BB.Application.Jobs;
using BB.Jobs.Definitions;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using BB.Jobs.Metrics;
using BB.Observability;
using BB.Observability.Errors;
using Hangfire.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BB.Jobs.Execution;

/// <summary>
/// The single method Hangfire stores for every job (D7, docs/plans/BACKGROUND-JOBS-PLAN.md §3 "Flow of one run"). For one
/// attempt it:
/// <list type="number">
/// <item>starts a <see cref="BackgroundRun"/> (own trace, <c>labels.job</c> = definition id, <c>labels.job_run_id</c>);</item>
/// <item>finds the definition (<see cref="UnknownJobDefinitionException"/>, not retried) and reads the input
/// (<see cref="JobInputException"/>, not retried);</item>
/// <item>runs the job in the attempt's DI scope, under the definition's timeout, and, unless it allows concurrent runs,
/// through <see cref="IJobLock"/>: a run that finds the lock held elsewhere ends as <see cref="SkippedResult"/>;</item>
/// <item>on failure logs once with an error id and its error code (<c>error.code</c>: the use case's code of a
/// <see cref="JobFailedException"/> / <see cref="JobInputException"/> made from a failed result, else <c>SYS-PLT-0001</c>;
/// docs/plans/ERROR-HANDLING-PLAN.md §7), puts the id, the code and a safe message on the exception for the history, and
/// rethrows so Hangfire applies the definition's retries.</item>
/// </list>
/// Never rename this type, its namespace, its assembly or <see cref="RunAsync"/>: queued jobs name them.
/// </summary>
public sealed partial class JobDispatcher
{
    /// <summary>The result of a run that did not run because another run held the definition's lock (state Skipped).</summary>
    public const string SkippedResult = "skipped: already running";

    /// <summary>
    /// The result of a scheduled occurrence created after its definition was paused (state Skipped): Hangfire still had
    /// the recurring job, e.g. a pause whose Hangfire change was interrupted until the next sync (PR 9 review finding 6).
    /// Occurrences queued before the pause still run, as the API promises.
    /// </summary>
    public const string PausedResult = "skipped: paused";

    private readonly IServiceProvider _services;
    private readonly JobDefinitionRegistry _registry;
    private readonly IJobHistoryStore _history;
    private readonly JobsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<JobDispatcher> _logger;

    internal JobDispatcher(
        IServiceProvider services,
        JobDefinitionRegistry registry,
        IJobHistoryStore history,
        JobsOptions options,
        TimeProvider timeProvider,
        ILogger<JobDispatcher> logger)
    {
        _services = services;
        _registry = registry;
        _history = history;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Runs one attempt of <paramref name="definitionId"/>. Hangfire passes <paramref name="performContext"/> and
    /// <paramref name="cancellationToken"/> (cancelled when the run is deleted or the server stops).
    /// </summary>
    /// <returns><see cref="SkippedResult"/> when skipped, otherwise null.</returns>
    public async Task<string?> RunAsync(string definitionId, string inputJson, PerformContext? performContext, CancellationToken cancellationToken)
    {
        var runId = performContext?.BackgroundJob?.Id ?? "local";
        using var run = BackgroundRun.Start(_logger, definitionId);
        using var runScope = _logger.BeginScope(new Dictionary<string, object> { [LogFields.JobRunId] = runId });
        var started = _timeProvider.GetTimestamp();
        var outcome = JobsMetrics.Outcomes.Failed;
        JobDefinition? definition = null;
        try
        {
            if (!_registry.TryGetRegistration(definitionId, out var registration))
            {
                throw new UnknownJobDefinitionException(definitionId);
            }

            definition = registration.Definition;
            var input = JobInput.Deserialize(registration.InputType, inputJson);
            var attempt = Parameter<int?>(performContext, JobParameters.Attempt, allowStale: false) ?? 1;
            var trigger = Enum.TryParse<JobTrigger>(Parameter<string>(performContext, JobParameters.Trigger), out var parsed) ? parsed : JobTrigger.Manual;
            var operationId = Guid.TryParse(Parameter<string>(performContext, JobParameters.OperationId), out var operation) ? operation : Guid.Empty;

            using var timeout = new CancellationTokenSource(definition.Timeout, _timeProvider);
            using var token = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            var context = new JobContext(
                _registry.ServiceName,
                runId,
                definitionId,
                trigger,
                attempt,
                operationId,
                Parameter<string>(performContext, JobParameters.RequestedBy),
                _timeProvider,
                _options.History.ProgressInterval,
                performContext is null ? null : (progress, ct) => WriteProgressAsync(runId, progress, ct),
                token.Token);

            if (trigger == JobTrigger.Recurring && definition.Kind == JobKind.Recurring
                && performContext?.BackgroundJob is { } job && await CreatedWhilePausedAsync(definitionId, job.CreatedAt))
            {
                outcome = JobsMetrics.Outcomes.Skipped;
                RunPaused(_logger);
                return PausedResult;
            }

            RunStarted(_logger, attempt, trigger);
            if (performContext is not null)
            {
                await RecordStartAsync(runId, run.TraceId.ToHexString());
            }

            bool ran;
            try
            {
                ran = await ExecuteAsync(registration, input, context, token.Token);
            }
            catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new JobTimeoutException(definitionId, definition.Timeout, ex);
            }
            finally
            {
                await FlushProgressAsync(context);
            }

            if (!ran)
            {
                outcome = JobsMetrics.Outcomes.Skipped;
                RunSkipped(_logger);
                return SkippedResult;
            }

            outcome = JobsMetrics.Outcomes.Succeeded;
            RunSucceeded(_logger, _timeProvider.GetElapsedTime(started).TotalSeconds);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Deleted by an operator, or the server is stopping (Hangfire requeues the run): not a failure.
            outcome = JobsMetrics.Outcomes.Cancelled;
            RunCancelled(_logger);
            throw;
        }
        catch (Exception ex)
        {
            outcome = ex is JobTimeoutException ? JobsMetrics.Outcomes.Timeout : JobsMetrics.Outcomes.Failed;
            var code = JobErrorMessages.CodeOf(ex);
            ErrorId errorId;
            using (_logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorCode] = code }))
            {
                errorId = run.Fail(ex, NextStep(ex, definition, performContext));
            }

            JobFailure.Attach(ex, errorId, JobErrorMessages.Sanitize(ex), code);
            throw;
        }
        finally
        {
            JobsMetrics.RecordRun(_registry.ServiceName, definitionId, outcome, _timeProvider.GetElapsedTime(started));
        }
    }

    /// <returns>False when the definition's lock was held elsewhere and the job did not run.</returns>
    private async Task<bool> ExecuteAsync(JobRegistration registration, object input, JobContext context, CancellationToken cancellationToken)
    {
        if (registration.Definition.AllowConcurrent)
        {
            await InvokeAsync(registration, input, context, cancellationToken);
            return true;
        }

        // One run at a time on every pod; the lock lasts as long as the run and ends with it (or the pod's session).
        var outcome = await _services.GetRequiredService<IJobLock>().RunAsync(
            registration.Definition.Id,
            TimeSpan.Zero,
            token => InvokeAsync(registration, input, context, token),
            cancellationToken);
        return outcome == JobLockOutcome.Ran;
    }

    private Task InvokeAsync(JobRegistration registration, object input, JobContext context, CancellationToken cancellationToken) =>
        registration.InvokeAsync(_services.GetRequiredService(registration.JobType), input, context, cancellationToken);

    /// <summary>
    /// Whether the occurrence was created after its definition was paused (JOB_SCHEDULES); when the flag cannot be read
    /// the run goes on (the registrar's sync is what keeps a paused schedule out of Hangfire).
    /// </summary>
    private async Task<bool> CreatedWhilePausedAsync(string definitionId, DateTime createdAt)
    {
        if (_services.GetService<IJobScheduleStore>() is not { } schedules)
        {
            return false;
        }

        try
        {
            return await schedules.PausedSinceAsync(definitionId, CancellationToken.None) is { } pausedAt
                && DateTime.SpecifyKind(createdAt, DateTimeKind.Utc) >= pausedAt;
        }
        catch (Exception ex)
        {
            PausedCheckFailed(_logger, ex);
            return false;
        }
    }

    private async Task RecordStartAsync(string runId, string traceId)
    {
        try
        {
            await _history.RecordStartAsync(runId, traceId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            HistoryNotUpdated(_logger, ex, "trace id");
        }
    }

    private async Task WriteProgressAsync(string runId, JobProgress progress, CancellationToken cancellationToken)
    {
        try
        {
            await _history.UpdateProgressAsync(runId, progress, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Progress is for the UI: the run goes on without it.
            HistoryNotUpdated(_logger, ex, "progress");
        }
    }

    private async Task FlushProgressAsync(JobContext context)
    {
        try
        {
            await context.FlushProgressAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            HistoryNotUpdated(_logger, ex, "progress");
        }
    }

    private static string NextStep(Exception exception, JobDefinition? definition, PerformContext? performContext)
    {
        if (definition is null || exception is UnknownJobDefinitionException or JobInputException)
        {
            return "it is not retried; the run is Failed";
        }

        // Hangfire's own count of automatic retries (AutomaticRetry's "RetryCount" parameter).
        var retries = Parameter<int?>(performContext, "RetryCount") ?? 0;
        return retries < definition.Retries
            ? $"it is retried automatically (retry {retries + 1} of {definition.Retries})"
            : "no automatic retry is left; the run is Failed";
    }

    private static T? Parameter<T>(PerformContext? performContext, string name, bool allowStale = true)
    {
        if (performContext is null)
        {
            return default;
        }

        try
        {
            return performContext.GetJobParameter<T>(name, allowStale);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A parameter BB.Jobs did not write (an older run, or another serializer): use the default.
            return default;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Job run started: attempt {Attempt}, trigger {Trigger}")]
    private static partial void RunStarted(ILogger logger, int attempt, JobTrigger trigger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Job run succeeded in {DurationSeconds:0.###} s")]
    private static partial void RunSucceeded(ILogger logger, double durationSeconds);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Job run skipped: another run of the definition holds its lock")]
    private static partial void RunSkipped(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Job run cancelled (deleted by an operator, or the server is stopping)")]
    private static partial void RunCancelled(ILogger logger);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Job run skipped: its recurring definition was paused before this occurrence was created")]
    private static partial void RunPaused(ILogger logger);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Could not read whether the job's definition is paused; the run goes on")]
    private static partial void PausedCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Could not save the {What} of the job run; the run goes on")]
    private static partial void HistoryNotUpdated(ILogger logger, Exception exception, string what);
}
