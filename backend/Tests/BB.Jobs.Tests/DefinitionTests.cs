using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using BB.Jobs.Tests.Support;
using Hangfire;
using Hangfire.States;

namespace BB.Jobs.Tests;

/// <summary>Definitions and the registry's rules, the state mapping of §7 and the per-definition retry policy.</summary>
public sealed class DefinitionTests
{
    [Fact]
    public void The_registry_applies_the_environment_overrides_and_the_default_time_zone()
    {
        var options = new JobsOptions { TimeZone = "Asia/Riyadh" };
        options.Definitions["test.a.daily"] = new JobDefinitionOverride { Cron = "30 4 * * *" };

        var registry = Registry(options, Recurring("test.a.daily", "0 2 * * *"), TestDefinitions.Work("test.b.manual"));

        Assert.True(registry.TryGet("test.a.daily", out var daily));
        Assert.Equal("30 4 * * *", daily.Cron);
        Assert.Equal("Asia/Riyadh", daily.TimeZone);
        Assert.Equal(["test.a.daily"], registry.Recurring.Select(d => d.Id));
        Assert.False(registry.TryGet("test.c.none", out _));
    }

    [Theory]
    [InlineData("sales.messaging.purge", "must start with the service name")]
    [InlineData("test.purge", "is not a definition id")]
    [InlineData("test.Messaging.purge", "is not a definition id")]
    [InlineData("test.messaging.purge!", "is not a definition id")]
    public void A_definition_id_must_follow_the_rules(string id, string expected)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Registry(new JobsOptions(), TestDefinitions.Work(id)));

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_broken_rule_is_reported_at_once()
    {
        var options = new JobsOptions();
        options.Definitions["test.x.unknown"] = new JobDefinitionOverride { Cron = "* * * * *" };

        var exception = Assert.Throws<InvalidOperationException>(() => Registry(
            options,
            TestDefinitions.Work("test.a.one") with { Kind = JobKind.Recurring },
            TestDefinitions.Work("test.a.two") with { Cron = "* * * * *" },
            TestDefinitions.Work("test.a.three") with { Retries = 11, Queue = "other", Timeout = TimeSpan.Zero },
            Recurring("test.a.four", "* * * * *") with { TimeZone = "Mars/Olympus" },
            TestDefinitions.Work("test.a.five") with { NameAr = "" },
            TestDefinitions.Work("test.a.five")));

        Assert.Contains("'test.a.one' is recurring: Cron must have 5 fields", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'test.a.two' is on demand", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'test.a.three': Retries", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'test.a.three': Timeout", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'test.a.three': Queue", exception.Message, StringComparison.Ordinal);
        Assert.Contains("time zone 'Mars/Olympus' is unknown", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'test.a.five' needs an English and an Arabic name", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'test.a.five' is registered twice", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Jobs:Definitions:test.x.unknown", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Platform_names_follow_the_service()
    {
        Assert.Equal("sales.jobs.history-purge", PlatformJobs.HistoryPurgeId("sales"));
        Assert.Equal("SalesDb", PlatformJobs.DefaultConnectionStringName("sales"));
        Assert.Equal("StockControlDb", PlatformJobs.DefaultConnectionStringName("stock-control"));
        Assert.Equal(
            ["sales.messaging.purge", "sales.jobs.history-purge"],
            PlatformJobs.LockNames("sales", [
                TestDefinitions.Work("sales.messaging.purge", allowConcurrent: false),
                TestDefinitions.Work("sales.reports.build", allowConcurrent: true),
            ]));
    }

    [Theory]
    [InlineData("Scheduled", null, JobRunState.Scheduled)]
    [InlineData("Enqueued", null, JobRunState.Queued)]
    [InlineData("Awaiting", null, JobRunState.Queued)]
    [InlineData("Processing", null, JobRunState.Running)]
    [InlineData("Succeeded", null, JobRunState.Succeeded)]
    [InlineData("Succeeded", JobDispatcher.SkippedResult, JobRunState.Skipped)]
    [InlineData("Succeeded", "\"" + JobDispatcher.SkippedResult + "\"", JobRunState.Skipped)]
    [InlineData("Failed", null, JobRunState.Failed)]
    [InlineData("Deleted", null, JobRunState.Cancelled)]
    [InlineData("Custom", null, null)]
    public void Hangfire_states_map_to_run_states(string hangfireState, string? result, JobRunState? expected)
    {
        Assert.Equal(expected, JobStateMapper.Map(hangfireState, result));
    }

    [Fact]
    public void Applied_states_map_with_their_result()
    {
        Assert.Equal(JobRunState.Skipped, JobStateMapper.Map(new SucceededState(JobDispatcher.SkippedResult, 1, 1)));
        Assert.Equal(JobRunState.Succeeded, JobStateMapper.Map(new SucceededState(null, 1, 1)));
        Assert.Equal(JobRunState.Queued, JobStateMapper.Map(new EnqueuedState("critical")));
    }

    [Fact]
    public void A_failure_is_handed_over_once_per_job()
    {
        var handoff = new JobFailureHandoff();
        handoff.Put("7", new JobFailure("ABCD-1234", "first"));
        handoff.Put("7", new JobFailure("EFGH-5678", "second"));

        Assert.Equal(new JobFailure("EFGH-5678", "second"), handoff.Take("7"));
        Assert.Null(handoff.Take("7"));
        Assert.Null(handoff.Take("8"));
        Assert.Equal("second", JobFailure.Find(new JobFailure(null, "second"), new SucceededState(null, 1, 1))!.Message);
        Assert.Null(JobFailure.Find(null, new SucceededState(null, 1, 1)));
    }

    [Fact]
    public void The_retry_policy_is_the_definitions_and_never_retries_unknown_definitions_or_bad_input()
    {
        var policy = DefinitionRetryFilter.PolicyFor(TestDefinitions.Work("test.a.one", retries: 4) with { RetryDelaysSeconds = [5, 60] });

        Assert.Equal(4, policy.Attempts);
        Assert.Equal([5, 60], policy.DelaysInSeconds);
        Assert.Equal(AttemptsExceededAction.Fail, policy.OnAttemptsExceeded);
        Assert.False(policy.LogEvents);
        Assert.Equal([typeof(UnknownJobDefinitionException), typeof(JobInputException)], policy.ExceptOn);
    }

    [Fact]
    public void Dispatcher_jobs_store_only_the_stable_method_and_the_definitions_queue()
    {
        var job = DispatcherJob.Create("test.a.one", """{"items":1}""", JobDefinition.CriticalQueue);

        Assert.Equal(typeof(JobDispatcher), job.Type);
        Assert.Equal(nameof(JobDispatcher.RunAsync), job.Method.Name);
        Assert.Equal(JobDefinition.CriticalQueue, job.Queue);
        Assert.True(DispatcherJob.TryRead(job, out var id, out var input));
        Assert.Equal("test.a.one", id);
        Assert.Equal("""{"items":1}""", input);
    }

    private static JobDefinitionRegistry Registry(JobsOptions options, params JobDefinition[] definitions) =>
        new("test", definitions.Select(JobRegistration.Create<WorkJob, WorkInput>), options);

    private static JobDefinition Recurring(string id, string cron) =>
        TestDefinitions.Work(id) with { Kind = JobKind.Recurring, Cron = cron };
}
