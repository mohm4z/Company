using BB.Messaging.Outbox;
using Microsoft.AspNetCore.Builder;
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
using Workflow.Domain.Errors;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Running cases follow their definition to a new version: a plan is checked against the cases as they stand, the
/// migration round moves them where they are, and a case that cannot move stays on its version with the reason.
/// </summary>
public sealed class VersionMoveFlowTests : IAsyncLifetime
{
    /// <summary>Version 1: an order is reviewed, then it is done.</summary>
    private const string First = """
        {
          "schemaVersion": 1,
          "key": "buying.order",
          "owner": "buying",
          "name": { "en": "Order", "ar": "طلب" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "REVIEW", "kind": "task", "name": { "en": "Review", "ar": "مراجعة" },
              "task": { "title": { "en": "Review the order", "ar": "مراجعة الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "REVIEW", "trigger": "automatic", "order": 1 },
            { "code": "APPROVE", "from": "REVIEW", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" } }
          ]
        }
        """;

    /// <summary>Version 2: the review is called a check now, and a signature follows it.</summary>
    private const string Second = """
        {
          "schemaVersion": 1,
          "key": "buying.order",
          "owner": "buying",
          "name": { "en": "Order", "ar": "طلب" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
              "task": { "title": { "en": "Check the order", "ar": "تدقيق الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "SIGN", "kind": "task", "name": { "en": "Sign", "ar": "توقيع" },
              "task": { "title": { "en": "Sign the order", "ar": "توقيع الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "APPROVE", "from": "CHECK", "to": "SIGN", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" } },
            { "code": "SIGNED", "from": "SIGN", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Signed", "ar": "وقع" } }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Ali = Guid.Parse("a0000000-0000-0000-0000-000000000001");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 13, 5, 0, 0, TimeSpan.Zero));
    private WebApplication _app = null!;
    private readonly List<Guid> _cases = [];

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

        var clerk = new PersonRecord("buying", Ali, null, [("CLERKS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(clerk, default))).IsSuccess);

        // Three orders begin on version 1, and Ali takes the review of the first; then version 2 is published.
        await Publish(First);
        for (var number = 1; number <= 3; number++)
        {
            var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
                new StartCaseInput("buying.order", $"PO-{number}", null, null, null, Requester, null), default));
            Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
            _cases.Add(started.Value.Case.Id);
        }

        var review = (await Case(_cases[0])).Tasks[0].Id;
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(review, Ali, default))).IsSuccess);
        await Publish(Second);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Running_cases_move_to_the_new_version_where_they_are_and_go_on_by_its_rules()
    {
        var plan = await Plan(new MigrationInput("buying.order", null, 1, 2, new Dictionary<string, string> { ["REVIEW"] = "CHECK" }));
        Assert.True(plan.IsSuccess, string.Join("; ", plan.Errors));
        Assert.Equal(("Planned", 3, 3, 0), (plan.Value.Status, plan.Value.Checked, plan.Value.Movable, plan.Value.Moved));
        Assert.Equal(0, await Rounds().MigrateAsync(default));
        Assert.Equal(1, (await Case(_cases[0])).DefinitionVersion);

        var id = plan.Value.Id;
        Assert.Equal("Running", (await In(services => services.GetRequiredService<MigrationService>().ExecuteAsync(id, Requester, default))).Value.Status);
        Assert.Equal(WorkflowErrors.Migration.AlreadyRunning, Assert.Single((await In(services => services.GetRequiredService<MigrationService>().ExecuteAsync(id, Requester, default))).Errors));
        Assert.Equal(3, await Rounds().MigrateAsync(default));
        Assert.Equal(0, await Rounds().MigrateAsync(default));
        var done = (await In(services => services.GetRequiredService<MigrationService>().GetAsync(id, default))).Value;
        Assert.Equal(("Completed", 3, 0), (done.Status, done.Moved, done.Refused));
        Assert.Equal(WorkflowErrors.Migration.Closed, Assert.Single((await In(services => services.GetRequiredService<MigrationService>().ExecuteAsync(id, Requester, default))).Errors));

        // The first order: on version 2, in the step under its new code, and the review is still Ali's.
        var moved = await Case(_cases[0]);
        Assert.Equal((2, "CHECK", "Running"), (moved.DefinitionVersion, moved.Step, moved.Status));
        var task = Assert.Single(moved.Tasks);
        Assert.Equal(("CHECK", "Reserved", (Guid?)Ali), (task.Step, task.Status, task.Assignee));
        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(_cases[0], Requester, default));
        var line = Assert.Single(history.Value, entry => entry.Kind == "VersionChanged");
        Assert.Equal(("REVIEW", "CHECK"), (line.FromStep, line.ToStep));

        // It goes on by the rules of version 2: after the approval a signature, which version 1 never had.
        Assert.True((await Complete(task.Id, "APPROVE")).IsSuccess);
        var signing = await Case(_cases[0]);
        Assert.Equal("SIGN", signing.Step);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(signing.Tasks[0].Id, Ali, default))).IsSuccess);
        Assert.True((await Complete(signing.Tasks[0].Id, "SIGNED")).IsSuccess);
        Assert.Equal(("Completed", "DONE"), ((await Case(_cases[0])).Status, (await Case(_cases[0])).Outcome));

        var events = await In(async services => await services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.EventType == "CaseVersionChanged").ToListAsync());
        Assert.Equal(3, events.Count);
        Assert.All(events, message => Assert.Contains(id.ToString("D"), message.Payload, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_case_that_cannot_move_stays_on_its_version_with_the_reason()
    {
        // The map names a step that does not exist, then steps of two kinds: the plan itself is refused.
        Assert.Equal(WorkflowErrorCodes.Migration.Invalid.Code, Assert.Single((await Plan(new MigrationInput("buying.order", null, 1, 2, new Dictionary<string, string> { ["NOPE"] = "CHECK" }))).Errors).Code);
        Assert.Equal(WorkflowErrorCodes.Migration.Invalid.Code, Assert.Single((await Plan(new MigrationInput("buying.order", null, 1, 2, new Dictionary<string, string> { ["REVIEW"] = "DONE" }))).Errors).Code);
        Assert.Equal(WorkflowErrors.Definition.NotFound, Assert.Single((await Plan(new MigrationInput("buying.order", null, 1, 7, null))).Errors));

        // Without a map the review has no step to go to: the check says so before anything moves.
        var plan = await Plan(new MigrationInput("buying.order", null, 1, 2, null));
        Assert.True(plan.IsSuccess, string.Join("; ", plan.Errors));
        Assert.Equal((3, 0), (plan.Value.Checked, plan.Value.Movable));
        Assert.Contains("Step 'REVIEW' is not in version 2", plan.Value.Refusals[0].Reason, StringComparison.Ordinal);

        var id = plan.Value.Id;
        Assert.True((await In(services => services.GetRequiredService<MigrationService>().ExecuteAsync(id, Requester, default))).IsSuccess);
        Assert.Equal(0, await Rounds().MigrateAsync(default));
        Assert.Equal(0, await Rounds().MigrateAsync(default));
        var done = (await In(services => services.GetRequiredService<MigrationService>().GetAsync(id, default))).Value;
        Assert.Equal(("Completed", 0, 3, 3), (done.Status, done.Moved, done.Refused, done.Refusals.Count));
        Assert.Contains(done.Refusals, refusal => refusal.RootCaseId == _cases[1] && refusal.Reason.Contains("REVIEW", StringComparison.Ordinal));

        // The orders are as they were, and finish by the rules of version 1.
        var still = await Case(_cases[0]);
        Assert.Equal((1, "REVIEW"), (still.DefinitionVersion, still.Step));
        Assert.True((await Complete(still.Tasks[0].Id, "APPROVE")).IsSuccess);
        Assert.Equal("Completed", (await Case(_cases[0])).Status);
        Assert.Single(await In(services => services.GetRequiredService<MigrationService>().ListAsync(50, default)));
    }

    private WorkerRounds Rounds() => _app.Services.GetRequiredService<WorkerRounds>();

    private Task<BB.Domain.Result<MigrationDto>> Plan(MigrationInput input) =>
        In(services => services.GetRequiredService<MigrationService>().PlanAsync(input, Requester, default));

    private Task<BB.Domain.Result<TaskDto>> Complete(Guid taskId, string action) =>
        In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Ali, new ActionInput(action, null, null, null), default));

    private async Task<CaseDto> Case(Guid id)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(id, Requester, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return found.Value;
    }

    private async Task Publish(string document)
    {
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
