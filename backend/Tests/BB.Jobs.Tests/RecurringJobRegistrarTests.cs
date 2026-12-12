using BB.Jobs.Definitions;
using BB.Jobs.Hosting;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BB.Jobs.Tests;

/// <summary>The recurring-job registration (D10): paused definitions and removed definitions.</summary>
public sealed class RecurringJobRegistrarTests
{
    private readonly FakeRecurringJobStore _hangfire = new();
    private readonly FakeHistoryStore _schedules = new();

    [Fact]
    public async Task Every_recurring_definition_that_is_not_paused_is_registered()
    {
        var registrar = Create(Recurring("test.a.daily", "0 2 * * *"), Recurring("test.b.hourly", "0 * * * *", "Asia/Riyadh"), OnDemand("test.c.manual"));

        var sync = await registrar.SyncAsync(CancellationToken.None);

        Assert.Equal(["test.a.daily", "test.b.hourly"], sync.Registered);
        Assert.Equal(["test.a.daily", "test.b.hourly"], _hangfire.Jobs.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Asia/Riyadh", _hangfire.Jobs["test.b.hourly"]!.TimeZone);
        Assert.Equal("UTC", _hangfire.Jobs["test.a.daily"]!.TimeZone);
        Assert.Empty(sync.Removed);
    }

    [Fact]
    public async Task A_paused_definition_is_removed_from_Hangfire_and_comes_back_when_resumed()
    {
        var registrar = Create(Recurring("test.a.daily", "0 2 * * *"), Recurring("test.b.hourly", "0 * * * *"));
        await registrar.SyncAsync(CancellationToken.None);

        _schedules.Paused.Add("test.b.hourly");
        var paused = await registrar.SyncAsync(CancellationToken.None);

        Assert.Equal(["test.b.hourly"], paused.Removed);
        Assert.Equal(["test.a.daily"], _hangfire.Jobs.Keys);

        _schedules.Paused.Clear();
        var resumed = await registrar.SyncAsync(CancellationToken.None);

        Assert.Contains("test.b.hourly", resumed.Registered);
        Assert.Contains("test.b.hourly", _hangfire.Jobs.Keys);
    }

    [Fact]
    public async Task Recurring_jobs_no_definition_has_any_more_are_removed()
    {
        // A definition removed from the code, and one that became on-demand.
        _hangfire.Jobs["test.old.removed"] = null;
        _hangfire.Jobs["test.c.manual"] = null;
        var registrar = Create(Recurring("test.a.daily", "0 2 * * *"), OnDemand("test.c.manual"));

        var sync = await registrar.SyncAsync(CancellationToken.None);

        Assert.Equal(["test.c.manual", "test.old.removed"], sync.Removed);
        Assert.Equal(["test.a.daily"], _hangfire.Jobs.Keys);
    }

    [Fact]
    public async Task Definitions_without_a_JOB_LOCK_row_are_reported()
    {
        _schedules.Locks.Add("test.a.daily");
        var registrar = Create(
            Recurring("test.a.daily", "0 2 * * *"),
            OnDemand("test.c.manual"),
            OnDemand("test.d.parallel") with { AllowConcurrent = true });

        var sync = await registrar.SyncAsync(CancellationToken.None);

        Assert.Equal(["test.c.manual"], sync.MissingLocks);
    }

    [Fact]
    public async Task A_cron_override_of_the_environment_is_what_gets_registered()
    {
        var options = new JobsOptions();
        options.Definitions["test.a.daily"] = new JobDefinitionOverride { Cron = "15 3 * * *", TimeZone = "Europe/London" };
        var registrar = Create(options, Recurring("test.a.daily", "0 2 * * *"));

        await registrar.SyncAsync(CancellationToken.None);

        Assert.Equal("15 3 * * *", _hangfire.Jobs["test.a.daily"]!.Cron);
        Assert.Equal("Europe/London", _hangfire.Jobs["test.a.daily"]!.TimeZone);
    }

    private RecurringJobRegistrar Create(params JobDefinition[] definitions) => Create(new JobsOptions(), definitions);

    private RecurringJobRegistrar Create(JobsOptions options, params JobDefinition[] definitions) => new(
        new JobDefinitionRegistry("test", definitions.Select(JobRegistration.Create<WorkJob, WorkInput>), options),
        _hangfire,
        _schedules,
        new RecurringJobSyncHooks(),
        Options.Create(options),
        TimeProvider.System,
        NullLogger<RecurringJobRegistrar>.Instance);

    private static JobDefinition Recurring(string id, string cron, string? timeZone = null) =>
        TestDefinitions.Work(id, allowConcurrent: false) with { Kind = JobKind.Recurring, Cron = cron, TimeZone = timeZone };

    private static JobDefinition OnDemand(string id) => TestDefinitions.Work(id, allowConcurrent: false);
}
