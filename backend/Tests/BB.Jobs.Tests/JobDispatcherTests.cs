using BB.Application.Jobs;
using BB.Jobs.Errors;
using BB.Domain.Errors;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.Hosting;
using BB.Jobs.Tests.Support;
using BB.Observability;
using BB.Observability.Errors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BB.Jobs.Tests;

/// <summary>
/// The dispatcher without Hangfire (docs/plans/BACKGROUND-JOBS-PLAN.md §14 J3): unknown definition, input errors, skipped on
/// lock, timeout, failure with an error id. The Oracle tests run the same paths through a real Hangfire server.
/// </summary>
public sealed class JobDispatcherTests : IDisposable
{
    private readonly FakeJobLock _lock = new();
    private readonly FakeHistoryStore _history = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly JobRecorder _recorder = new();
    private ServiceProvider? _provider;

    public void Dispose() => _provider?.Dispose();

    [Fact]
    public async Task A_run_executes_the_job_with_its_input_and_reports_progress()
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.work")));

        var result = await dispatcher.RunAsync("test.unit.work", """{"items":2,"delayMs":1}""", null, CancellationToken.None);

        Assert.Null(result);
        var run = Assert.Single(_recorder.Finished);
        Assert.Equal("test.unit.work", run.DefinitionId);
        Assert.Equal(1, run.Attempt);
        Assert.Empty(_lock.Names);
        var started = Assert.Single(_logs.Entries, e => e.Message.StartsWith("Job run started", StringComparison.Ordinal));
        Assert.Equal("test.unit.work", started.Properties[LogFields.Job]);
        Assert.Equal("local", started.Properties[LogFields.JobRunId]);
        Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task An_unknown_definition_fails_once_with_an_error_id_and_is_not_retried()
    {
        var dispatcher = Create();

        var exception = await Assert.ThrowsAsync<UnknownJobDefinitionException>(
            () => dispatcher.RunAsync("test.gone.job", "{}", null, CancellationToken.None));

        var error = Assert.Single(_logs.At(LogLevel.Error));
        var errorId = Assert.IsType<string>(error.Properties[LogFields.ErrorId]);
        Assert.True(ErrorId.IsValid(errorId));
        Assert.Equal("test.gone.job", error.Properties[LogFields.Job]);
        Assert.Contains("not retried", error.Message, StringComparison.Ordinal);
        var failure = JobFailure.FromException(exception);
        Assert.Equal(errorId, failure.ErrorId);
        Assert.Equal("This worker has no job definition 'test.gone.job'.", failure.Message);
        Assert.Equal((JobErrorCodes.Definition.NotFound.Code, JobErrorCodes.Definition.NotFound.Code), (failure.Code, error.Properties[LogFields.ErrorCode]));
    }

    [Theory]
    [InlineData("""{"items":5000}""", "Items")]
    [InlineData("not json", "not a valid WorkInput")]
    [InlineData("null", "not null")]
    public async Task An_invalid_input_fails_without_running_the_job(string inputJson, string expected)
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.work")));

        var exception = await Assert.ThrowsAsync<JobInputException>(
            () => dispatcher.RunAsync("test.unit.work", inputJson, null, CancellationToken.None));

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.Empty(_recorder.Started);
        var error = Assert.Single(_logs.At(LogLevel.Error));
        var failure = JobFailure.FromException(exception);
        Assert.Equal((JobErrorCodes.Run.Input.Invalid.Code, JobErrorCodes.Run.Input.Invalid.Code), (failure.Code, error.Properties[LogFields.ErrorCode]));
        Assert.Equal(error.Properties[LogFields.ErrorId], failure.ErrorId);
    }

    [Theory]
    [InlineData(JobLockOutcome.HeldElsewhere)]
    [InlineData(JobLockOutcome.RanRecently)]
    public async Task A_run_that_finds_its_lock_held_is_skipped(JobLockOutcome outcome)
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.single", allowConcurrent: false)));
        _lock.Outcome = outcome;

        var result = await dispatcher.RunAsync("test.unit.single", "{}", null, CancellationToken.None);

        Assert.Equal(JobDispatcher.SkippedResult, result);
        Assert.Equal(["test.unit.single"], _lock.Names);
        Assert.Empty(_recorder.Started);
        Assert.Contains(_logs.Entries, e => e.Message.StartsWith("Job run skipped", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_definition_without_concurrency_runs_inside_its_lock()
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.single", allowConcurrent: false)));

        var result = await dispatcher.RunAsync("test.unit.single", "{}", null, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(["test.unit.single"], _lock.Names);
        Assert.Single(_recorder.Finished);
    }

    [Fact]
    public async Task A_run_that_outlives_its_timeout_is_cancelled_and_fails_with_a_timeout()
    {
        var dispatcher = Create(JobRegistration.Create<WaitJob, WaitInput>(TestDefinitions.Wait("test.unit.wait", TimeSpan.FromMilliseconds(200))));

        var exception = await Assert.ThrowsAsync<JobTimeoutException>(
            () => dispatcher.RunAsync("test.unit.wait", """{"ms":30000}""", null, CancellationToken.None));

        Assert.Single(_recorder.Cancelled);
        Assert.Equal("The run of 'test.unit.wait' did not finish within its timeout of 0.2 s.", exception.Message);
        Assert.IsAssignableFrom<OperationCanceledException>(exception.InnerException);
        Assert.Equal(exception.Message, JobFailure.FromException(exception).Message);
        Assert.Single(_logs.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_failure_is_logged_once_with_an_error_id_and_shown_only_by_its_type()
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.work", retries: 2)));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => dispatcher.RunAsync("test.unit.work", """{"failTimes":1}""", null, CancellationToken.None));

        var error = Assert.Single(_logs.At(LogLevel.Error));
        Assert.Same(exception, error.Exception);
        Assert.Contains("retried automatically (retry 1 of 2)", error.Message, StringComparison.Ordinal);
        var failure = JobFailure.FromException(exception);
        Assert.Equal(error.Properties[LogFields.ErrorId], failure.ErrorId);
        Assert.Equal("The job failed with InvalidOperationException; the details are in the logs under the error id.", failure.Message);
        Assert.DoesNotContain("hunter2", failure.Message, StringComparison.Ordinal);
        Assert.Equal((PlatformErrorCodes.Unexpected.Code, PlatformErrorCodes.Unexpected.Code), (failure.Code, error.Properties[LogFields.ErrorCode]));
    }

    [Fact]
    public async Task A_failed_result_lands_on_the_run_with_its_own_code_and_message()
    {
        var dispatcher = Create(JobRegistration.Create<RefuseJob, RefuseInput>(TestDefinitions.Work("test.unit.refuse")));

        var exception = await Assert.ThrowsAsync<JobFailedException>(
            () => dispatcher.RunAsync("test.unit.refuse", """{"limit":5}""", null, CancellationToken.None));

        Assert.Equal(RefuseJob.LimitExceeded.Code, Assert.Single(exception.Errors).Code);
        var error = Assert.Single(_logs.At(LogLevel.Error));
        var failure = JobFailure.FromException(exception);
        Assert.Equal((RefuseJob.LimitExceeded.Code, RefuseJob.LimitExceeded.Code), (failure.Code, error.Properties[LogFields.ErrorCode]));
        Assert.Equal(error.Properties[LogFields.ErrorId], failure.ErrorId);
        Assert.Equal($"The batch is over the limit of 5. ({RefuseJob.LimitExceeded.Code})", failure.Message);
    }

    [Fact]
    public void A_successful_result_does_not_throw() => BB.Domain.Result.Success().ThrowIfFailed();

    [Fact]
    public void A_job_input_refused_by_its_use_case_records_the_use_case_code()
    {
        // As the purge jobs throw it when their handler refuses the input (Sales, Inventory, Integration workers).
        var exception = new JobInputException([PlatformErrorCodes.Request.Malformed.ToError("OlderThanDays")]);

        Assert.Equal(PlatformErrorCodes.Request.Malformed.Code, JobErrorMessages.CodeOf(exception));
        Assert.Equal($"OlderThanDays: {PlatformErrorCodes.Request.Malformed.Message} ({PlatformErrorCodes.Request.Malformed.Code})", exception.Message);
        Assert.Equal(JobErrorCodes.Run.Input.Invalid.Code, JobErrorMessages.CodeOf(new JobInputException("Items: out of range")));
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, JobErrorMessages.CodeOf(new JobTimeoutException("test.unit.wait", TimeSpan.FromSeconds(1), new OperationCanceledException())));
    }

    [Fact]
    public async Task A_job_failed_exception_is_shown_with_its_message()
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.work")));

        var exception = await Assert.ThrowsAsync<JobFailedException>(
            () => dispatcher.RunAsync("test.unit.work", """{"failTimes":1,"safeFailure":true}""", null, CancellationToken.None));

        Assert.Equal(WorkJob.SafeMessage, JobFailure.FromException(exception).Message);
        Assert.Contains("no automatic retry is left", Assert.Single(_logs.At(LogLevel.Error)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_by_Hangfire_is_not_a_failure()
    {
        var dispatcher = Create(JobRegistration.Create<WaitJob, WaitInput>(TestDefinitions.Wait("test.unit.wait")));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => dispatcher.RunAsync("test.unit.wait", "{}", null, cancel.Token));

        Assert.Single(_recorder.Cancelled);
        Assert.Empty(_logs.At(LogLevel.Error));
        Assert.Contains(_logs.Entries, e => e.Message.StartsWith("Job run cancelled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_attempt_gets_its_own_trace()
    {
        var dispatcher = Create(JobRegistration.Create<WorkJob, WorkInput>(TestDefinitions.Work("test.unit.work")));
        using var outer = new System.Diagnostics.Activity("request").Start();

        await dispatcher.RunAsync("test.unit.work", "{}", null, CancellationToken.None);

        Assert.Same(outer, System.Diagnostics.Activity.Current);
    }

    private JobDispatcher Create(params JobRegistration[] registrations)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton(_recorder);
        services.AddScoped<WorkJob>();
        services.AddScoped<WaitJob>();
        services.AddScoped<RefuseJob>();
        services.AddSingleton<IJobLock>(_lock);
        _provider = services.BuildServiceProvider();
        var options = new JobsOptions();
        return new JobDispatcher(
            _provider,
            new JobDefinitionRegistry("test", registrations, options),
            _history,
            options,
            TimeProvider.System,
            _provider.GetRequiredService<ILogger<JobDispatcher>>());
    }
}
