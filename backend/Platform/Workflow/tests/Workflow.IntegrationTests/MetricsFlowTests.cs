using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Observability;
using Workflow.Application.Ports;
using Workflow.Domain.Engine;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// The measures of the service (the meter Company.Workflow) and the backlog view of an operator, through the real
/// host over a real database, heard with a listener on the meter of this host only.
/// </summary>
public sealed class MetricsFlowTests : IAsyncLifetime
{
    private const string SignOff = "definition=buying.sign-off";

    /// <summary>A desk that gives each delivery to a clerk, one at a time for a person.</summary>
    private const string Intake = """
        {
          "schemaVersion": 1,
          "key": "buying.intake",
          "owner": "buying",
          "name": { "en": "Intake", "ar": "استلام" },
          "queues": [
            { "code": "INTAKE", "name": { "en": "Intake desk", "ar": "مكتب الاستلام" }, "audience": { "groups": ["CLERKS"] },
              "distribution": "shortestQueue", "capacityPerPerson": 1 } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
              "task": { "title": { "en": "Check the delivery", "ar": "تدقيق التسليم" }, "queue": "INTAKE" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "CHECKED", "from": "CHECK", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Checked", "ar": "دقق" } }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
    private readonly List<(string Name, double Value, string Tags)> _measured = [];
    private MeterListener _listener = null!;
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = "kafka.invalid:9092",
            ["Authentication:Authority"] = "https://identity.invalid/",
        });
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        builder.Services.AddScoped<ICallerPermissions>(_ => new GrantedPermissions(CaseService.ReadAllPermission));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        // Only the meter this host made: other tests have hosts of their own in the same process.
        var factory = _app.Services.GetRequiredService<IMeterFactory>();
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == WorkflowMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Keep(instrument.Name, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Keep(instrument.Name, value, tags));
        _listener.Start();

        var clerk = new PersonRecord("buying", Clerk, null, [("CLERKS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(clerk, default))).IsSuccess);
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(SampleDocuments.SignOff, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        _listener.Dispose();
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task The_measures_say_what_this_pod_did_and_what_waits()
    {
        var kept = await Start("SO-1");
        await Start("SO-2");
        Assert.Equal(2, Sum("company.workflow.cases.started", SignOff));

        // The clerk signs the first one: a completed case, and two commands that were applied.
        var task = Assert.Single((await In(services => services.GetRequiredService<CaseService>().GetAsync(kept, Requester, default))).Value.Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Clerk, new ActionInput("DONE", null, null, null), default))).IsSuccess);
        Assert.Equal(1, Sum("company.workflow.cases.completed", SignOff));
        Assert.Equal(0, Sum("company.workflow.cases.cancelled", SignOff));
        Assert.Equal(2, Count("company.workflow.trigger.duration", "outcome=applied"));

        // Twenty hours later the reminder of the open sign-off is due; five minutes on it has waited that long.
        _clock.Advance(TimeSpan.FromHours(20));
        var backlog = await In(services => services.GetRequiredService<OperationsService>().BacklogAsync(default));
        Assert.Equal((1, 0L, 0, 0), (backlog.TimersDue, backlog.OldestTimerDueSeconds, backlog.TimersFailed, backlog.TasksOverdue));
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(300, (await In(services => services.GetRequiredService<OperationsService>().BacklogAsync(default))).OldestTimerDueSeconds);

        // The pod reads the backlog, and the gauges answer from that sample; the lag goes on growing until the next one.
        await _app.Services.GetRequiredService<BacklogSampler>().SampleAsync(default);
        _listener.RecordObservableInstruments();
        Assert.Equal((1, 300, 0), (Last("company.workflow.timers.due"), Last("company.workflow.timers.oldest_due_age"), Last("company.workflow.backlog.sample_age")));
        _clock.Advance(TimeSpan.FromMinutes(1));
        _listener.RecordObservableInstruments();
        Assert.Equal((360, 60), (Last("company.workflow.timers.oldest_due_age"), Last("company.workflow.backlog.sample_age")));

        // The rounds say how they ended: the timers round fired the reminder, the second retention round did not run.
        var rounds = _app.Services.GetRequiredService<IBackgroundRounds>();
        Assert.Equal(new RoundOutcome(RoundResult.Completed, 1), await rounds.RunAsync("timers", default));
        await rounds.RunAsync("retention", default);
        await rounds.RunAsync("retention", default);
        Assert.Equal(1, Sum("company.workflow.rounds.runs", "outcome=completed,round=timers"));
        Assert.Equal(1, Sum("company.workflow.rounds.runs", "outcome=completed,round=retention"));
        Assert.Equal(1, Sum("company.workflow.rounds.runs", "outcome=deferred,round=retention"));

        await _app.Services.GetRequiredService<BacklogSampler>().SampleAsync(default);
        _listener.RecordObservableInstruments();
        Assert.Equal((0, 0), (Last("company.workflow.timers.due"), Last("company.workflow.timers.oldest_due_age")));
    }

    [Fact]
    public async Task A_queue_says_what_it_gave_out_and_what_waits()
    {
        const string desk = "definition=buying.intake,queue=INTAKE";
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(Intake, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);

        // The one clerk gets the first delivery; the second waits for a free person.
        await Start("D-1", "buying.intake");
        await Start("D-2", "buying.intake");
        Assert.Equal(1, Sum("company.workflow.tasks.allocated", desk));

        _clock.Advance(TimeSpan.FromMinutes(2));
        var backlog = await In(services => services.GetRequiredService<OperationsService>().BacklogAsync(default));
        Assert.Equal(new QueueBacklogDto("buying.intake", "INTAKE", 1, 120), Assert.Single(backlog.Queues));
        Assert.Empty(backlog.Jobs);
        Assert.Empty(backlog.Incidents);
        Assert.Equal(0, backlog.KeptMessages);

        await _app.Services.GetRequiredService<BacklogSampler>().SampleAsync(default);
        _listener.RecordObservableInstruments();
        Assert.Equal((1, 120), (Sum("company.workflow.tasks.waiting", desk), Sum("company.workflow.tasks.oldest_waiting_age", desk)));
    }

    [Fact]
    public async Task The_backlog_counts_open_jobs_overdue_tasks_incidents_and_kept_messages()
    {
        foreach (var document in new[] { SampleDocuments.Settlement, SampleDocuments.Delivery })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }

        // A checked invoice waits for the worker that pays it; three minutes on, the job is that old.
        await ToPay("ST-1");
        _clock.Advance(TimeSpan.FromMinutes(3));
        var backlog = await In(services => services.GetRequiredService<OperationsService>().BacklogAsync(default));
        Assert.Equal(new JobBacklogDto("buying.pay", 1, 180), Assert.Single(backlog.Jobs));
        Assert.Equal(0, backlog.TasksOverdue);

        // A second invoice is left unchecked past its day; a payment that cannot be made; a message with no case yet.
        await Start("ST-2", "buying.settlement");
        _clock.Advance(TimeSpan.FromHours(25));
        var broken = await ToPay("ST-3");
        var jobId = await In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.Where(job => job.CaseId == broken).Select(job => job.Id).SingleAsync());
        Assert.True((await In(services => services.GetRequiredService<JobService>().FailAsync(jobId, new JobFailure("BROKEN", "bad account"), null, pull: true, default))).IsSuccess);
        var early = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "parcel-collected", null, "shipping.delivery", "ORD-9", null, "{\"tracking\":\"T-9\"}", null, "shipping"), default));
        Assert.Equal("Kept", early.Value.Outcome);

        backlog = await In(services => services.GetRequiredService<OperationsService>().BacklogAsync(default));
        Assert.Equal((1, 1), (backlog.TasksOverdue, backlog.KeptMessages));
        Assert.Equal(new IncidentBacklogDto("JobRetriesExhausted", 1), Assert.Single(backlog.Incidents));
        Assert.Equal(new JobBacklogDto("buying.pay", 1, 180 + (25 * 3600)), Assert.Single(backlog.Jobs));

        await _app.Services.GetRequiredService<BacklogSampler>().SampleAsync(default);
        _listener.RecordObservableInstruments();
        Assert.Equal(1, Sum("company.workflow.jobs.open", "job_type=buying.pay"));
        Assert.Equal(180 + (25 * 3600), Sum("company.workflow.jobs.oldest_age", "job_type=buying.pay"));
        Assert.Equal(1, Sum("company.workflow.incidents.open", "kind=JobRetriesExhausted"));
        Assert.Equal((1, 1), (Last("company.workflow.tasks.overdue_open"), Last("company.workflow.messages.kept")));

        // Nobody opens the order within the day the message is kept for: the messages round drops it and says so.
        _clock.Advance(TimeSpan.FromDays(2));
        await _app.Services.GetRequiredService<IBackgroundRounds>().RunAsync("messages", default);
        Assert.Equal(1, Sum("company.workflow.messages.expired", string.Empty));
        Assert.Equal(0, (await In(services => services.GetRequiredService<OperationsService>().BacklogAsync(default))).KeptMessages);
    }

    [Fact]
    public async Task A_command_that_loses_the_race_for_its_case_runs_again()
    {
        var caseId = await Start("SO-3");
        var task = Assert.Single((await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default))).Value.Tasks);

        // While the clerk's claim is being applied, someone else changes the case: the first attempt cannot be saved.
        var attempts = 0;
        var claimed = await In(async services =>
        {
            var runner = services.GetRequiredService<CaseRunner>();
            var clerk = await runner.ActorAsync(Clerk, default);
            return await runner.RunAsync(
                caseId,
                null,
                clerk,
                (context, work) =>
                {
                    if (attempts++ == 0)
                    {
                        In(other => other.GetRequiredService<WorkflowDbContext>().Cases
                            .Where(row => row.Id == caseId)
                            .ExecuteUpdateAsync(row => row.SetProperty(changed => changed.Version, changed => changed.Version + 1))).GetAwaiter().GetResult();
                    }

                    return CaseEngine.Claim(context, work, task.Id, clerk);
                },
                default);
        });

        // The command ran again on the case as it then stood, and the claim is there once.
        Assert.True(claimed.IsSuccess, string.Join("; ", claimed.Errors));
        Assert.Equal(2, attempts);
        Assert.Equal(1, Sum("company.workflow.pipeline.retries", string.Empty));
        Assert.Equal(Clerk, (await In(services => services.GetRequiredService<TaskService>().GetAsync(task.Id, Clerk, default))).Value.Assignee);
        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, default));
        Assert.Single(history.Value, line => line.Kind == "TaskClaimed");
    }

    private void Keep(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var text = string.Join(",", tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}").Order(StringComparer.Ordinal));
        lock (_measured)
        {
            _measured.Add((name, value, text));
        }
    }

    private double Sum(string name, string tags)
    {
        lock (_measured)
        {
            return _measured.Where(entry => entry.Name == name && entry.Tags == tags).Sum(entry => entry.Value);
        }
    }

    private int Count(string name, string tags)
    {
        lock (_measured)
        {
            return _measured.Count(entry => entry.Name == name && entry.Tags == tags);
        }
    }

    private double Last(string name)
    {
        lock (_measured)
        {
            return _measured.Last(entry => entry.Name == name).Value;
        }
    }

    /// <summary>A settlement whose invoice the clerk checked: its job waits for a worker.</summary>
    private async Task<Guid> ToPay(string businessKey)
    {
        var caseId = await Start(businessKey, "buying.settlement");
        var check = Assert.Single((await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default))).Value.Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(check.Id, Clerk, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(check.Id, Clerk, new ActionInput("OK", null, null, null), default))).IsSuccess);
        return caseId;
    }

    private async Task<Guid> Start(string businessKey, string definitionKey = "buying.sign-off")
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput(definitionKey, businessKey, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value.Case.Id;
    }

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
