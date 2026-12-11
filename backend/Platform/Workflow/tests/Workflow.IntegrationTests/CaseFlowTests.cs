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
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Engine;
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// A case from import to its end through the real host: the services of the application, the store over a real
/// database, the outbox. The host is built and mapped but not started, so Kafka is named and never reached.
/// </summary>
public sealed class CaseFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Manager = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Accountant = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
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
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        Assert.True((await In(services => Person(services, Manager, "MANAGERS", "FINANCE"))).IsSuccess);
        Assert.True((await In(services => Person(services, Accountant, "FINANCE"))).IsSuccess);
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(SampleDocuments.Purchase, null, Requester, default));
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
    public async Task A_case_runs_from_start_to_end_and_tells_the_other_systems()
    {
        var started = await Start("PO-1", 5000);
        Assert.True(started.Created);
        Assert.Equal("MANAGER", started.Case.Step);
        var caseId = started.Case.Id;

        // The same business key answers the open case instead of a second one.
        var again = await Start("PO-1", 5000);
        Assert.False(again.Created);
        Assert.Equal(caseId, again.Case.Id);

        // Only a member of the group sees the task; the requester does not.
        Assert.Empty(await Tasks(TaskView.Available, Requester));
        var managerTask = Assert.Single(await Tasks(TaskView.Available, Manager));
        var opened = await In(services => services.GetRequiredService<TaskService>().GetAsync(managerTask.Id, Manager, default));
        Assert.Equal(["APPROVE", "REJECT"], opened.Value.Actions.Select(action => action.Code));

        var approved = await Complete(managerTask.Id, Manager, "{\"note\":\"ok\"}");
        Assert.True(approved.IsSuccess, string.Join("; ", approved.Errors));

        // Finance: the manager already acted on this case, so only the accountant may approve.
        var financeTask = Assert.Single(await Tasks(TaskView.Available, Accountant));
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(financeTask.Id, Manager, default))).IsSuccess);
        Assert.Equal(WorkflowErrors.Action.NotPermitted, Assert.Single((await Complete(financeTask.Id, Manager, null)).Errors));
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ReleaseAsync(financeTask.Id, Manager, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(financeTask.Id, Accountant, default))).IsSuccess);
        Assert.Equal(financeTask.Id, Assert.Single(await Tasks(TaskView.Mine, Accountant)).Id);
        Assert.True((await Complete(financeTask.Id, Accountant, null)).IsSuccess);

        // The job waits for the client system; its answer closes the case.
        var jobId = await In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.Select(job => job.Id).SingleAsync());
        Assert.True((await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, "{\"number\":\"R-9\"}", "buying", default))).IsSuccess);

        var closed = await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default));
        Assert.Equal("Completed", closed.Value.Status);
        Assert.Equal("APPROVED", closed.Value.Outcome);
        Assert.Equal("R-9", closed.Value.Variables.GetProperty("record").GetProperty("number").GetString());

        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, default));
        Assert.Equal(Enumerable.Range(1, history.Value.Count).Select(seq => (long)seq), history.Value.Select(line => line.Seq));
        Assert.Equal("CaseClosed", history.Value[^1].Kind);

        // Every change left its event in the outbox, in the transaction of the change.
        var events = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .OrderBy(message => message.Id).Select(message => message.Topic + ":" + message.EventType).ToListAsync());
        Assert.Equal("workflow.definitions.v1:DefinitionPublished", events.First(name => !name.StartsWith("audit.", StringComparison.Ordinal)));
        // The import and the publication of the definition are audited: who did what to which version.
        Assert.True(events.Count(name => name == "audit.entries.v1:AuditEntryRecorded") >= 2);
        Assert.Contains("workflow.cases.v1:CaseStarted", events);
        Assert.Contains("workflow.tasks.v1:TaskCreated", events);
        Assert.Contains("workflow.tasks.v1:TaskCompleted", events);
        Assert.Contains("workflow.jobs.v1:JobCreated", events);
        Assert.Equal("workflow.cases.v1:CaseCompleted", events[^1]);

        // Each topic numbers the events of the case on its own, from 1 and without a gap.
        var numbered = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.Topic == "workflow.cases.v1" || message.Topic == "workflow.tasks.v1" || message.Topic == "workflow.jobs.v1")
            .OrderBy(message => message.Id).Select(message => new { message.Topic, message.Payload }).ToListAsync());
        var topics = numbered.GroupBy(row => row.Topic).ToList();
        Assert.Equal(3, topics.Count);
        Assert.All(topics, topic => Assert.Equal(
            Enumerable.Range(1, topic.Count()).Select(seq => (long)seq),
            topic.Select(row => System.Text.Json.Nodes.JsonNode.Parse(row.Payload)!["caseSeq"]!.GetValue<long>())));

        // The business key is free again once the case is closed, and the new case counts from 1.
        var second = await Start("PO-1", 10);
        Assert.True(second.Created);
        var restarted = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.EventType == "CaseStarted").OrderBy(message => message.Id).Select(message => message.Payload).LastAsync());
        var start = System.Text.Json.Nodes.JsonNode.Parse(restarted)!;
        Assert.Equal((second.Case.Id, 1L), (start["caseId"]!.GetValue<Guid>(), start["caseSeq"]!.GetValue<long>()));
    }

    [Fact]
    public async Task Two_pods_changing_one_case_do_not_both_win()
    {
        var caseId = (await Start("PO-2", 10)).Case.Id;
        await using var first = _app.Services.CreateAsyncScope();
        await using var second = _app.Services.CreateAsyncScope();

        foreach (var (scope, person) in new[] { (first, Manager), (second, Accountant) })
        {
            var runner = scope.ServiceProvider.GetRequiredService<CaseRunner>();
            runner.DeferSave = true;
            var actor = await runner.ActorAsync(person, default);
            var claimed = await runner.RunAsync(caseId, null, actor, (context, work) => CaseEngine.Claim(context, work, work.Tasks[0].Id, actor), default);
            Assert.True(claimed.IsSuccess, string.Join("; ", claimed.Errors));
        }

        await first.ServiceProvider.GetRequiredService<IWorkflowStore>().SaveAsync(default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.ServiceProvider.GetRequiredService<IWorkflowStore>().SaveAsync(default));
        Assert.Equal(Manager, Assert.Single(await Tasks(TaskView.Mine, Manager)).Assignee);
        Assert.Empty(await Tasks(TaskView.Mine, Accountant));
    }

    [Fact]
    public async Task A_refused_command_leaves_nothing_behind()
    {
        var refused = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.purchase", "PO-3", null, null, "{\"amount\":-5}", Requester, null), default));
        Assert.Equal(WorkflowErrors.Case.VariablesInvalid.Code, Assert.Single(refused.Errors).Code);
        var unknown = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.nothing", null, null, null, null, Requester, null), default));
        Assert.Equal(WorkflowErrors.Definition.NotFound, Assert.Single(unknown.Errors));

        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
    }

    [Fact]
    public void Every_operation_of_the_slice_has_its_route()
    {
        var routes = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToList();

        Assert.Contains("/v1/definitions/{id:guid}/publish", routes);
        Assert.Contains("/v1/cases/", routes);
        Assert.Contains("/v1/cases/{id:guid}/actions/{code}", routes);
        Assert.Contains("/v1/tasks/{id:guid}/complete", routes);
        Assert.Contains("/v1/jobs/{id:guid}/complete", routes);
        Assert.Contains("/v1/directory/{source}/people/{subject:guid}", routes);
    }

    private static Task<BB.Domain.Result> Person(IServiceProvider services, Guid subject, params string[] groups) =>
        services.GetRequiredService<DirectoryService>().UpsertAsync(
            new PersonRecord("buying", subject, null, [.. groups.Select(group => (group, "*"))], []), default);

    private async Task<Application.Models.StartedCaseDto> Start(string businessKey, decimal amount)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.purchase", businessKey, null, null, $"{{\"amount\":{amount}}}", Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private Task<IReadOnlyList<Application.Models.TaskDto>> Tasks(TaskView view, Guid person) =>
        In(services => services.GetRequiredService<TaskService>().ListAsync(view, person, 50, default));

    private Task<BB.Domain.Result<Application.Models.TaskDto>> Complete(Guid taskId, Guid person, string? inputs) =>
        In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, person, new ActionInput("APPROVE", inputs, null, null), default));

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
