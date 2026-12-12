using BB.Messaging.Outbox;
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
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Engine;
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Parallel branches and a called case through the real host over a real database: the tree is stored, loaded and
/// moved as one, and two pods that finish two branches at once join the parent once.
/// </summary>
public sealed class ForkAndCallFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Reviewer = Guid.Parse("55555555-5555-5555-5555-555555555555");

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
        // These tests read every case as an operator would; who may read what has its own tests.
        builder.Services.AddScoped<ICallerPermissions>(_ => new GrantedPermissions(CaseService.ReadAllPermission));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        var person = await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(
            new PersonRecord("buying", Reviewer, null, [("FINANCE", "*"), ("LEGAL", "*"), ("BUYERS", "*")], []), default));
        Assert.True(person.IsSuccess);

        // The called definition is published first: a call step is refused while its target has no published version.
        foreach (var document in new[] { SampleDocuments.VendorCheck, SampleDocuments.Review })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }
    }

    [Fact]
    public async Task A_root_variable_update_is_stored_on_both_open_branches()
    {
        var root = await Start("branch-update");
        var result = await In(services => services.GetRequiredService<CaseService>().SetVariablesAsync(
            root.Id, """{"vendor":"new vendor"}""", Requester, null, default));
        Assert.True(result.IsSuccess);
        Assert.Equal(2, root.Children.Count);
        foreach (var child in root.Children)
        {
            var branch = await In(services => services.GetRequiredService<CaseService>().GetAsync(child.Id, Requester, default));
            Assert.Equal("new vendor", branch.Value.Variables.GetProperty("vendor").GetString());
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_fork_and_a_call_run_through_the_store_and_tell_the_other_systems()
    {
        var root = await Start("RV-1");
        Assert.Equal(("REVIEWS", root.Id, null), (root.Step, root.RootCaseId, root.ParentCaseId));
        Assert.Equal(["FINANCE", "LEGAL"], root.Children.Select(child => child.BranchCode));

        // The branches are cases of their own in the store; the list of cases shows the root only.
        Assert.Equal(3, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
        Assert.Equal(root.Id, Assert.Single(await In(services => services.GetRequiredService<CaseService>().ListAsync(Requester, false, 50, default))).Id);
        var tasks = await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Reviewer, 50, default));
        Assert.Equal(["FIN_REVIEW", "LEGAL_REVIEW"], tasks.Select(task => task.Step).Order());

        Assert.True((await Complete(tasks.Single(task => task.Step == "FIN_REVIEW").Id, "FIN_APPROVE", "{\"finNote\":\"within budget\"}")).IsSuccess);
        var waiting = await Get(root.Id);
        Assert.Equal(("REVIEWS", "LEGAL"), (waiting.Step, Assert.Single(waiting.Children).BranchCode));

        Assert.True((await Complete(tasks.Single(task => task.Step == "LEGAL_REVIEW").Id, "LEGAL_APPROVE", null)).IsSuccess);

        // Both agreed: the parent went on to the call step, which opened a case on the other definition.
        var calling = await Get(root.Id);
        var check = Assert.Single(calling.Children);
        Assert.Equal(("VENDOR", "buying.vendor-check", "CHECK", null), (calling.Step, check.DefinitionKey, check.Step, check.BranchCode));
        var called = await Get(check.Id);
        Assert.Equal((root.Id, root.Id, "RV-1"), (called.RootCaseId, called.ParentCaseId, called.BusinessKey));
        Assert.Equal("ACME", called.Variables.GetProperty("vendor").GetString());
        Assert.False(called.Variables.TryGetProperty("finNote", out _));

        // A child is stopped through its root only.
        var refused = await In(services => services.GetRequiredService<CaseService>().CancelAsync(check.Id, "no", Requester, null, default));
        Assert.Equal(WorkflowErrors.Case.NotRoot, Assert.Single(refused.Errors));

        Assert.True((await Complete(Assert.Single(called.Tasks).Id, "SCORE", "{\"score\":7}")).IsSuccess);

        var closed = await Get(root.Id);
        Assert.Equal(("Completed", "APPROVED", "DONE"), (closed.Status, closed.Outcome, closed.Step));
        Assert.Empty(closed.Children);
        var arrivals = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.Where(@case => @case.Id == root.Id).Select(@case => @case.Arrivals).SingleAsync());
        Assert.Contains("within budget", arrivals, StringComparison.Ordinal);
        Assert.Contains("CLEARED", arrivals, StringComparison.Ordinal);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync(@case => @case.Status == CaseStatus.Running)));

        // The children tell their own events, under the key of the tree.
        var events = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.Topic == "workflow.cases.v1").OrderBy(message => message.Id).ToListAsync());
        Assert.Equal(1, events.Count(message => message.EventType == "CaseStarted"));
        Assert.Equal(3, events.Count(message => message.EventType == "ChildCaseStarted"));
        Assert.Equal(3, events.Count(message => message.EventType == "ChildCaseCompleted"));
        Assert.Equal("CaseCompleted", events[^1].EventType);
        Assert.Single(events.Select(message => message.MessageKey).Distinct());
    }

    [Fact]
    public async Task Two_pods_finishing_two_branches_at_once_join_the_parent_once()
    {
        var root = await Start("RV-2");
        var tasks = await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Reviewer, 50, default));
        var finance = tasks.Single(task => task.Step == "FIN_REVIEW");
        var legal = tasks.Single(task => task.Step == "LEGAL_REVIEW");
        await using var first = _app.Services.CreateAsyncScope();
        await using var second = _app.Services.CreateAsyncScope();

        foreach (var (scope, task, action) in new[] { (first, finance, "FIN_APPROVE"), (second, legal, "LEGAL_APPROVE") })
        {
            var runner = scope.ServiceProvider.GetRequiredService<CaseRunner>();
            runner.DeferSave = true;
            var actor = await runner.ActorAsync(Reviewer, default);
            var done = await runner.RunAsync(task.CaseId, null, actor,
                (context, work) => CaseEngine.Complete(context, work, task.Id, actor, new ManualAction(action, Domain.Data.OrderedMap<Domain.Data.DataValue>.Empty)), default);
            Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        }

        // Each pod saw one arrival of two. Both touched the parent, so the second one is turned away whole.
        await first.ServiceProvider.GetRequiredService<IWorkflowStore>().SaveAsync(default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.ServiceProvider.GetRequiredService<IWorkflowStore>().SaveAsync(default));
        var between = await Get(root.Id);
        Assert.Equal(("REVIEWS", "LEGAL"), (between.Step, Assert.Single(between.Children).BranchCode));

        // Its retry reads the first arrival and fires the join.
        Assert.True((await Complete(legal.Id, "LEGAL_APPROVE", null)).IsSuccess);
        var joined = await Get(root.Id);
        Assert.Equal("VENDOR", joined.Step);
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync(@case => @case.DefinitionKey == "buying.vendor-check")));
    }

    [Fact]
    public async Task A_rejection_and_a_cancelled_root_stop_the_cases_under_them()
    {
        var rejected = await Start("RV-3");
        var tasks = await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Reviewer, 50, default));
        Assert.True((await Complete(tasks.Single(task => task.Step == "LEGAL_REVIEW").Id, "LEGAL_REJECT", null)).IsSuccess);

        var closed = await Get(rejected.Id);
        Assert.Equal(("Completed", "REJECTED"), (closed.Status, closed.Outcome));
        Assert.Empty(await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Reviewer, 50, default)));
        var statuses = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases
            .Where(@case => @case.ParentCaseId == rejected.Id).OrderBy(@case => @case.BranchCode).Select(@case => @case.Status).ToListAsync());
        Assert.Equal([CaseStatus.Cancelled, CaseStatus.Completed], statuses);

        var withdrawn = await Start("RV-4");
        Assert.True((await In(services => services.GetRequiredService<CaseService>().CancelAsync(withdrawn.Id, "withdrawn", Requester, null, default))).IsSuccess);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync(@case => @case.Status == CaseStatus.Running)));
        Assert.Empty(await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Reviewer, 50, default)));
        var told = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>().CountAsync(message => message.EventType == "ChildCaseCancelled"));
        Assert.Equal(3, told);
    }

    private async Task<CaseDto> Start(string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.review", businessKey, null, null, "{\"vendor\":\"ACME\"}", Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value.Case;
    }

    private async Task<CaseDto> Get(Guid id)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(id, Reviewer, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return found.Value;
    }

    private Task<BB.Domain.Result<TaskDto>> Complete(Guid taskId, string action, string? inputs) =>
        In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Reviewer, new ActionInput(action, inputs, null, null), default));

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
