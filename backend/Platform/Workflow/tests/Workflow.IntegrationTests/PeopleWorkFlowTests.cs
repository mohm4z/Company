using BB.Messaging.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Data;
using Workflow.Domain.Engine;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Votes, the escalation chain and tasks that change hands, through the real host over a real database with a
/// clock the test moves. The test runs the rounds of the worker itself.
/// </summary>
public sealed class PeopleWorkFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid First = Guid.Parse("a1111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("a2222222-2222-2222-2222-222222222222");
    private static readonly Guid Third = Guid.Parse("a3333333-3333-3333-3333-333333333333");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");
    private static readonly Guid Colleague = Guid.Parse("c2222222-2222-2222-2222-222222222222");
    private static readonly Guid Supervisor = Guid.Parse("c3333333-3333-3333-3333-333333333333");
    private static readonly Guid Boss = Guid.Parse("c4444444-4444-4444-4444-444444444444");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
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
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        PersonRecord[] people =
        [
            new("buying", Clerk, null, [("CLERKS", "*")], [("line", Boss)]),
            new("buying", Colleague, null, [("CLERKS", "*")], []),
            new("buying", Supervisor, null, [("SUPERVISORS", "*")], []),
            new("buying", Boss, null, [("DIRECTORS", "*")], []),
        ];
        foreach (var person in people)
        {
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(person, default))).IsSuccess);
        }

        foreach (var document in new[] { SampleDocuments.Committee, SampleDocuments.SignOff })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_committee_votes_through_the_store_until_a_rule_is_met()
    {
        var caseId = await Start("buying.committee", "CM-1");
        foreach (var voter in new[] { First, Second, Third })
        {
            Assert.Equal("VOTE", Assert.Single(await Tasks(TaskView.Mine, voter)).Step);
        }

        Assert.True((await Complete(First, "APPROVE", "{\"note\":\"fine by me\"}")).IsSuccess);
        Assert.True((await Complete(Second, "APPROVE", null)).IsSuccess);
        var waiting = await Case(caseId);
        Assert.Equal(("VOTE", "Running"), (waiting.Step, waiting.Status));
        Assert.Equal(Third, Assert.Single(waiting.Tasks).Assignee);
        Assert.False(waiting.Variables.TryGetProperty("note", out _));

        Assert.True((await Complete(Third, "APPROVE", "{\"note\":\"agreed\"}")).IsSuccess);
        var closed = await Case(caseId);
        Assert.Equal(("Completed", "APPROVED"), (closed.Status, closed.Outcome));
        Assert.Equal("agreed", closed.Variables.GetProperty("note").GetString());

        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, default));
        Assert.Equal(2, history.Value.Count(line => line.Kind == "VoteRecorded"));
        Assert.Equal(3, (await Events()).Count(name => name == "workflow.tasks.v1:TaskCompleted"));
    }

    [Fact]
    public async Task Two_pods_counting_two_votes_at_once_do_not_lose_one()
    {
        var caseId = await Start("buying.committee", "CM-2");
        await using var first = _app.Services.CreateAsyncScope();
        await using var second = _app.Services.CreateAsyncScope();
        foreach (var (scope, voter) in new[] { (first, First), (second, Second) })
        {
            var runner = scope.ServiceProvider.GetRequiredService<CaseRunner>();
            runner.DeferSave = true;
            var actor = await runner.ActorAsync(voter, default);
            var voted = await runner.RunAsync(caseId, null, actor,
                (context, work) => CaseEngine.Complete(context, work, work.Tasks.Single(task => task.Assignee == voter).Id, actor, new ManualAction("REJECT", OrderedMap<DataValue>.Empty)), default);
            Assert.True(voted.IsSuccess, string.Join("; ", voted.Errors));
        }

        // Each pod counted one refusal of the two the rule asks for. The count is on the case, so the second is turned away.
        await first.ServiceProvider.GetRequiredService<IWorkflowStore>().SaveAsync(default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.ServiceProvider.GetRequiredService<IWorkflowStore>().SaveAsync(default));
        Assert.Equal("Running", (await Case(caseId)).Status);

        // Its retry sees the first refusal and decides.
        Assert.True((await Complete(Second, "REJECT", null)).IsSuccess);
        var closed = await Case(caseId);
        Assert.Equal(("Completed", "REJECTED"), (closed.Status, closed.Outcome));
        Assert.Empty(await Tasks(TaskView.Mine, Third));
    }

    [Fact]
    public async Task The_worker_walks_the_escalation_chain_of_a_late_task()
    {
        var caseId = await Start("buying.sign-off", "SO-1");
        var task = Assert.Single(await Tasks(TaskView.Available, Clerk));
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        Assert.Equal(5, (await Case(caseId)).Timers.Count);

        // Four hours before the due time: the holder is reminded.
        _clock.Advance(TimeSpan.FromHours(20));
        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));
        Assert.Equal([Clerk], await Recipients("task-due-soon"));

        // The due time: the task is overdue and the manager of the holder is told.
        _clock.Advance(TimeSpan.FromHours(4));
        Assert.Equal(2, await Rounds().FireDueTimersAsync(default));
        Assert.Equal([Boss], await Recipients("task-overdue"));

        // A day late: the supervisors get the task, the clerk does not hold it any more.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));
        Assert.Empty(await Tasks(TaskView.Mine, Clerk));
        Assert.Empty(await Tasks(TaskView.Available, Colleague));
        Assert.Equal(task.Id, Assert.Single(await Tasks(TaskView.Available, Supervisor)).Id);

        // Two days late: the case goes to the director.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));
        Assert.Equal("DIRECTOR", (await Case(caseId)).Step);
        Assert.Empty(await Tasks(TaskView.Available, Supervisor));
        Assert.Equal("DIRECTOR", Assert.Single(await Tasks(TaskView.Available, Boss)).Step);

        var events = await Events();
        Assert.Equal(4, events.Count(name => name == "workflow.tasks.v1:TaskEscalated"));
        Assert.Equal(2, events.Count(name => name == "workflow.tasks.v1:TaskNotificationRequested"));
        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, default));
        Assert.Equal(4, history.Value.Count(line => line.Kind == "TaskEscalated"));
    }

    [Fact]
    public async Task A_task_changes_hands_by_delegation_and_by_an_administrator()
    {
        await Start("buying.sign-off", "SO-2");
        var task = Assert.Single(await Tasks(TaskView.Available, Clerk));
        var tasks = new Func<IServiceProvider, TaskService>(services => services.GetRequiredService<TaskService>());
        Assert.True((await In(services => tasks(services).ClaimAsync(task.Id, Clerk, default))).IsSuccess);

        var delegated = await In(services => tasks(services).DelegateAsync(task.Id, Clerk, Requester, "on leave", default));
        Assert.True(delegated.IsSuccess, string.Join("; ", delegated.Errors));
        Assert.Equal((Requester, Clerk), (delegated.Value.Assignee, delegated.Value.DelegatedBy));
        Assert.Equal(task.Id, Assert.Single(await Tasks(TaskView.Mine, Requester)).Id);
        Assert.Equal(WorkflowErrors.Task.NotHolder, Assert.Single((await In(services => tasks(services).DelegateAsync(task.Id, Clerk, Colleague, null, default))).Errors));

        var noReason = await In(services => tasks(services).ReassignAsync(task.Id, Supervisor, Colleague, null, default));
        Assert.Equal("reason", Assert.Single(noReason.Errors).Field);
        var reassigned = await In(services => tasks(services).ReassignAsync(task.Id, Supervisor, Colleague, "back at the desk", default));
        Assert.Equal((Colleague, null), (reassigned.Value.Assignee, reassigned.Value.DelegatedBy));

        var freed = await In(services => tasks(services).ReassignAsync(task.Id, Supervisor, null, "anyone may take it", default));
        Assert.Equal(("Ready", null), (freed.Value.Status, freed.Value.Assignee));
        Assert.Equal(task.Id, Assert.Single(await Tasks(TaskView.Available, Clerk)).Id);

        var events = await Events();
        Assert.Equal(3, events.Count(name => name == "workflow.tasks.v1:TaskAssigned"));
        Assert.Single(events, name => name == "workflow.tasks.v1:TaskReleased");

        var routes = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToList();
        Assert.Contains("/v1/tasks/{id:guid}/delegate", routes);
        Assert.Contains("/v1/tasks/{id:guid}/reassign", routes);
    }

    [Fact]
    public async Task A_task_is_not_handed_to_a_person_the_step_has_no_action_for()
    {
        // Only a clerk signs this one.
        var document = SampleDocuments.SignOff
            .Replace("\"buying.sign-off\"", "\"buying.clerk-sign-off\"", StringComparison.Ordinal)
            .Replace("\"from\": \"SIGN\", \"to\": \"SIGNED\", \"trigger\": \"manual\", \"order\": 1,",
                "\"from\": \"SIGN\", \"to\": \"SIGNED\", \"trigger\": \"manual\", \"order\": 1, \"rights\": { \"allow\": { \"groups\": [\"CLERKS\"] } },", StringComparison.Ordinal);
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);

        await Start("buying.clerk-sign-off", "CS-1");
        var task = Assert.Single(await Tasks(TaskView.Available, Clerk));
        var tasks = new Func<IServiceProvider, TaskService>(services => services.GetRequiredService<TaskService>());
        Assert.True((await In(services => tasks(services).ClaimAsync(task.Id, Clerk, default))).IsSuccess);

        // The supervisor is in the directory, and not as a clerk: neither the holder nor an administrator hands them the task.
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single((await In(services => tasks(services).DelegateAsync(task.Id, Clerk, Supervisor, "on leave", default))).Errors));
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single((await In(services => tasks(services).ReassignAsync(task.Id, Supervisor, Supervisor, "cover", default))).Errors));
        Assert.Equal(task.Id, Assert.Single(await Tasks(TaskView.Mine, Clerk)).Id);

        // Another clerk takes it and signs.
        var delegated = await In(services => tasks(services).DelegateAsync(task.Id, Clerk, Colleague, "on leave", default));
        Assert.True(delegated.IsSuccess, string.Join("; ", delegated.Errors));
        Assert.True((await In(services => tasks(services).CompleteAsync(task.Id, Colleague, new ActionInput("DONE", null, null, null), default))).IsSuccess);
    }

    [Fact]
    public async Task A_scheduler_outside_the_service_can_start_the_background_rounds()
    {
        await Start("buying.sign-off", "SO-3");
        var operations = new Func<IServiceProvider, OperationsService>(services => services.GetRequiredService<OperationsService>());

        // The rounds are named, so another service can plan them; the pods need not start them themselves.
        Assert.Equal(["timers", "messages", "distribution", "migrations", "retention"], (await In(services => Task.FromResult(operations(services).Rounds()))).Select(round => round.Name));
        Assert.Same(_app.Services.GetRequiredService<IBackgroundRounds>(), Rounds());

        Assert.Equal(0, (await In(services => operations(services).RunRoundAsync("timers", default))).Value.Handled);
        _clock.Advance(TimeSpan.FromHours(20));
        Assert.Equal(new RoundRunDto("timers", 1, "Completed", 0), (await In(services => operations(services).RunRoundAsync("timers", default))).Value);
        Assert.Equal(0, (await In(services => operations(services).RunRoundAsync("messages", default))).Value.Handled);
        Assert.Equal(WorkflowErrors.Round.NotFound, Assert.Single((await In(services => operations(services).RunRoundAsync("nothing", default))).Errors));

        var routes = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToList();
        Assert.Contains("/v1/operations/rounds", routes);
        Assert.Contains("/v1/operations/rounds/{name}/run", routes);
    }

    private WorkerRounds Rounds() => _app.Services.GetRequiredService<WorkerRounds>();

    private async Task<Guid> Start(string definitionKey, string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput(definitionKey, businessKey, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value.Case.Id;
    }

    private async Task<CaseDto> Case(Guid id)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(id, Requester, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return found.Value;
    }

    private Task<IReadOnlyList<TaskDto>> Tasks(TaskView view, Guid person) =>
        In(services => services.GetRequiredService<TaskService>().ListAsync(view, person, 50, default));

    /// <summary>The person completes the one task they hold.</summary>
    private async Task<BB.Domain.Result<TaskDto>> Complete(Guid person, string action, string? inputs)
    {
        var task = Assert.Single(await Tasks(TaskView.Mine, person));
        return await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, person, new ActionInput(action, inputs, null, null), default));
    }

    private Task<List<string>> Events() =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .OrderBy(message => message.Id).Select(message => message.Topic + ":" + message.EventType).ToListAsync());

    /// <summary>The people the one notification of this template names.</summary>
    private async Task<List<Guid>> Recipients(string template)
    {
        var payloads = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.EventType == "TaskNotificationRequested").Select(message => message.Payload).ToListAsync());
        var payload = Assert.Single(payloads, payload => payload.Contains(template, StringComparison.Ordinal));
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        var recipients = json.RootElement.EnumerateObject().Single(property => property.Name.Equals("recipients", StringComparison.OrdinalIgnoreCase)).Value;
        return [.. recipients.EnumerateArray().Select(recipient => recipient.EnumerateObject().Single().Value.GetGuid())];
    }

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
