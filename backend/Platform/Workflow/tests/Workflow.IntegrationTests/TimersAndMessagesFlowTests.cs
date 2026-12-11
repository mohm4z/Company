using BB.Messaging.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Timers and messages through the real host over a real database, with a clock the test moves. The host is built
/// and not started: the test runs the rounds of the worker itself, so nothing fires behind its back.
/// </summary>
public sealed class TimersAndMessagesFlowTests : IAsyncLifetime
{
    private const string Delivery = "shipping.delivery";
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Packer = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
    private WebApplication _app = null!;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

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
        // These tests read every case as an operator would; who may read what has its own tests.
        builder.Services.AddScoped<ICallerPermissions>(_ => new GrantedPermissions(CaseService.ReadAllPermission));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        var person = new PersonRecord("shipping", Packer, null, [("PACKERS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(person, default))).IsSuccess);
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(SampleDocuments.Delivery, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
        var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
        Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task The_worker_fires_a_due_timer_once_and_the_case_moves()
    {
        var caseId = await Start("ORD-1");
        await Pack();
        var waiting = await Case(caseId);
        var timer = Assert.Single(waiting.Timers);
        Assert.Equal(("Transition", "TIMEOUT", Now.AddDays(3)), (timer.Kind, timer.Ref, timer.DueAtUtc));

        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));

        var lost = await Case(caseId);
        Assert.Equal(("Completed", "LOST"), (lost.Status, lost.Outcome));
        Assert.Empty(lost.Timers);
        Assert.Equal("workflow.cases.v1:CaseCompleted", (await Events())[^1]);
    }

    [Fact]
    public async Task A_task_past_its_due_time_is_announced_once()
    {
        var caseId = await Start("ORD-2");
        _clock.Advance(TimeSpan.FromHours(5));

        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));

        Assert.Single(await Events(), name => name == "workflow.tasks.v1:TaskOverdue");
        Assert.Equal("PACK", (await Case(caseId)).Step);
        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, default));
        Assert.Equal("TaskOverdue", history.Value[^1].Kind);
    }

    [Fact]
    public async Task Of_two_pods_one_gets_a_due_timer_and_a_failing_timer_is_given_up()
    {
        await Start("ORD-3");
        _clock.Advance(TimeSpan.FromHours(5));
        var now = Now;

        var first = await In(services => services.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync("pod-a", now, now.AddSeconds(60), 50, default));
        var second = await In(services => services.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync("pod-b", now, now.AddSeconds(60), 50, default));
        var timerId = Assert.Single(first).TimerId;
        Assert.Empty(second);

        // A pod that died keeps nothing: its lease runs out.
        var later = now.AddSeconds(61);
        Assert.Single(await In(services => services.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync("pod-b", later, later.AddSeconds(60), 50, default)));

        var caseId = Assert.Single(first).CaseId;
        Task<WorkTimer> Row() => In(services => services.GetRequiredService<WorkflowDbContext>().Timers.AsNoTracking().SingleAsync(candidate => candidate.Id == timerId));
        Task<TimerPostponement> Postpone(string claim, DateTime at) => In(services => services.GetRequiredService<IWorkflowStore>()
            .PostponeTimerAsync(timerId, claim, at, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(15), 3, "boom", default));

        // The round that lost the timer comes back late: it fires nothing, frees nothing and postpones nothing.
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True((await In(services => services.GetRequiredService<TimerService>().FireAsync(caseId, timerId, "pod-a", default))).IsSuccess);
        await In(async services =>
        {
            await services.GetRequiredService<IWorkflowStore>().ReleaseTimerAsync(timerId, "pod-a", default);
            return true;
        });
        Assert.Equal(TimerPostponement.NotHeld, await Postpone("pod-a", later));
        var held = await Row();
        Assert.Equal((TimerStatus.Pending, 0, "pod-b"), (held.Status, held.Attempts, held.LeaseOwner));
        Assert.DoesNotContain("workflow.tasks.v1:TaskOverdue", await Events());

        // Two failed attempts of the round that holds it: the timer waits longer and is free for the next round.
        foreach (var attempt in Enumerable.Range(1, 2))
        {
            Assert.Equal(TimerPostponement.Postponed, await Postpone(attempt == 1 ? "pod-b" : "pod-c", Now));
            var row = await Row();
            Assert.Equal((attempt, TimerStatus.Pending), (row.Attempts, row.Status));
            Assert.Null(row.LeaseOwner);
            _clock.Advance(TimeSpan.FromMinutes(16));
            Assert.Single(await In(services => services.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync(attempt == 1 ? "pod-c" : "pod-d", Now, Now.AddSeconds(60), 50, default)));
        }

        // The third is the last allowed one. Nothing is written for it alone: the failure and its incident are one save.
        Assert.Equal(TimerPostponement.LastAttempt, await Postpone("pod-d", Now));
        Assert.Equal((2, TimerStatus.Pending), ((await Row()).Attempts, (await Row()).Status));
        Assert.True((await In(services => services.GetRequiredService<TimerService>().GiveUpAsync(caseId, timerId, "pod-b", "boom", default))).IsSuccess);
        Assert.Equal(TimerStatus.Pending, (await Row()).Status);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Incidents.CountAsync()));

        Assert.True((await In(services => services.GetRequiredService<TimerService>().GiveUpAsync(caseId, timerId, "pod-d", "boom", default))).IsSuccess);
        var failed = await Row();
        Assert.Equal((3, TimerStatus.Failed, "boom"), (failed.Attempts, failed.Status, failed.LastError));
        Assert.Null(failed.LeaseOwner);
        var incident = await In(services => services.GetRequiredService<WorkflowDbContext>().Incidents.AsNoTracking().SingleAsync());
        Assert.Equal((IncidentKind.TimerFailing, (Guid?)timerId, IncidentStatus.Open), (incident.Kind, incident.RefId, incident.Status));
    }

    [Fact]
    public async Task A_round_whose_claim_ran_out_fires_nothing_and_the_next_round_fires_once()
    {
        var caseId = await Start("ORD-9");
        _clock.Advance(TimeSpan.FromHours(5));
        var timerId = Assert.Single(await In(services => services.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync("round-1", Now, Now.AddSeconds(60), 50, default))).TimerId;

        // The round was slow: its lease ran out before it came to this timer, though nobody else took it yet.
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True((await In(services => services.GetRequiredService<TimerService>().FireAsync(caseId, timerId, "round-1", default))).IsSuccess);
        Assert.DoesNotContain("workflow.tasks.v1:TaskOverdue", await Events());

        // The next round claims it and fires it, once.
        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));
        Assert.Single(await Events(), name => name == "workflow.tasks.v1:TaskOverdue");
    }

    [Fact]
    public async Task A_message_reaches_its_case_once_whatever_the_door()
    {
        var caseId = await Start("ORD-4");
        await Pack();
        var messageId = Guid.NewGuid();

        var delivered = await Deliver(messageId, "parcel-collected", "ORD-4", "{\"tracking\":\"T-44\"}");
        Assert.Equal(("Applied", (Guid?)caseId), (delivered.Value.Outcome, delivered.Value.CaseId));
        var closed = await Case(caseId);
        Assert.Equal(("Completed", "DELIVERED"), (closed.Status, closed.Outcome));
        Assert.Equal("T-44", closed.Variables.GetProperty("tracking").GetString());

        // The same business message again, and a new case for the same key meanwhile: nothing happens to it.
        var next = await Start("ORD-4");
        await Pack();
        Assert.Equal("Duplicate", (await Deliver(messageId, "parcel-collected", "ORD-4", "{\"tracking\":\"T-44\"}")).Value.Outcome);
        Assert.Equal("TRANSIT", (await Case(next)).Step);
    }

    [Fact]
    public async Task A_message_that_comes_before_its_case_waits_for_it()
    {
        var early = await Deliver(Guid.NewGuid(), "parcel-collected", "ORD-5", "{\"tracking\":\"T-5\"}");
        Assert.Equal(("Kept", (Guid?)null), (early.Value.Outcome, early.Value.CaseId));

        var caseId = await Start("ORD-5");
        await Pack();

        var closed = await Case(caseId);
        Assert.Equal(("Completed", "T-5"), (closed.Status, closed.Variables.GetProperty("tracking").GetString()));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync()));
    }

    [Fact]
    public async Task The_pass_gives_a_kept_message_to_the_case_that_opened_since_and_drops_an_expired_one()
    {
        var caseId = await Start("ORD-6");
        await Pack();
        await In(async services =>
        {
            // A delivery that did not see the case yet, and one that nobody will ever take.
            var db = services.GetRequiredService<WorkflowDbContext>();
            db.KeptMessages.Add(KeptMessage.ForKey(Guid.NewGuid(), "parcel-collected", Delivery, "*", "ORD-6", "{\"tracking\":\"T-6\"}", Now, TimeSpan.FromDays(1)));
            db.KeptMessages.Add(KeptMessage.ForKey(Guid.NewGuid(), "parcel-collected", Delivery, "*", "ORD-0", "{\"tracking\":\"T-0\"}", Now.AddDays(-2), TimeSpan.FromDays(1)));
            return await db.SaveChangesAsync();
        });

        Assert.Equal(1, await Rounds().OfferKeptMessagesAsync(default));

        var closed = await Case(caseId);
        Assert.Equal(("Completed", "T-6"), (closed.Status, closed.Variables.GetProperty("tracking").GetString()));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync()));
    }

    [Fact]
    public async Task A_message_opens_a_case_and_a_refused_one_writes_nothing()
    {
        var placed = await Deliver(Guid.NewGuid(), "order-placed", "ORD-7", "{\"address\":\"Jeddah\"}");
        Assert.Equal("Started", placed.Value.Outcome);
        var opened = await Case(placed.Value.CaseId!.Value);
        Assert.Equal(("PACK", "ORD-7", "Jeddah"), (opened.Step, opened.BusinessKey, opened.Variables.GetProperty("address").GetString()));

        // Nobody waits for it at this step and its declaration does not keep it: refused, and it may be sent again.
        var cancelId = Guid.NewGuid();
        Assert.Equal(WorkflowErrors.Message.NotAwaited, Assert.Single((await Deliver(cancelId, "order-cancelled", "ORD-7", null)).Errors));
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync()));
        await Pack();
        Assert.Equal("Applied", (await Deliver(cancelId, "order-cancelled", "ORD-7", null)).Value.Outcome);
        Assert.Equal("CANCELLED", (await Case(opened.Id)).Outcome);

        Assert.Equal(WorkflowErrors.Message.Unknown, Assert.Single((await Deliver(Guid.NewGuid(), "order-shipped", "ORD-8", null)).Errors));
        Assert.Equal(WorkflowErrors.Message.PayloadInvalid.Code, Assert.Single((await Deliver(Guid.NewGuid(), "order-placed", "ORD-8", "{}")).Errors).Code);
        Assert.Equal(WorkflowErrors.Case.BusinessKeyRequired, Assert.Single((await Deliver(Guid.NewGuid(), "order-placed", null, "{}")).Errors));
    }

    [Fact]
    public void The_message_door_has_its_route()
    {
        var routes = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText);

        Assert.Contains("/v1/messages", routes);
    }

    private WorkerRounds Rounds() => _app.Services.GetRequiredService<WorkerRounds>();

    private async Task<Guid> Start(string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput(Delivery, businessKey, null, null, "{\"address\":\"Riyadh\"}", Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        Assert.True(started.Value.Created);
        return started.Value.Case.Id;
    }

    /// <summary>The packer completes the one task that is open.</summary>
    private async Task Pack()
    {
        var task = Assert.Single(await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Packer, 50, default)));
        var packed = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Packer, new ActionInput("PACKED", null, null, null), default));
        Assert.True(packed.IsSuccess, string.Join("; ", packed.Errors));
    }

    private async Task<CaseDto> Case(Guid id)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(id, null, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return found.Value;
    }

    private Task<BB.Domain.Result<DeliveryDto>> Deliver(Guid messageId, string name, string? businessKey, string? payload) =>
        In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(messageId, name, null, Delivery, businessKey, null, payload, null, "shipping"), default));

    private Task<List<string>> Events() =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .OrderBy(message => message.Id).Select(message => message.Topic + ":" + message.EventType).ToListAsync());

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
