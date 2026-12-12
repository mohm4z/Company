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
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Tasks that find their person by themselves: a push queue gives each task to who is free, a task that finds
/// nobody waits for the distribution round, and a later task goes back to who did the earlier work.
/// </summary>
public sealed class DistributionFlowTests : IAsyncLifetime
{
    /// <summary>An intake check from a queue that keeps the loads even, two tasks a person at most; the same person files it afterwards.</summary>
    private const string Intake = """
        {
          "schemaVersion": 1,
          "key": "buying.intake",
          "owner": "buying",
          "name": { "en": "Intake", "ar": "استلام" },
          "queues": [
            { "code": "INTAKE", "name": { "en": "Intake desk", "ar": "مكتب الاستلام" }, "audience": { "groups": ["CLERKS"] },
              "distribution": "shortestQueue", "capacityPerPerson": 2 } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
              "task": { "title": { "en": "Check the delivery", "ar": "تدقيق التسليم" }, "queue": "INTAKE" } },
            { "code": "FILE", "kind": "task", "name": { "en": "File", "ar": "حفظ" },
              "task": { "title": { "en": "File the papers", "ar": "حفظ الأوراق" }, "actors": { "groups": ["CLERKS"] },
                        "assignment": "retain", "retainFrom": "CHECK" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "CHECKED", "from": "CHECK", "to": "FILE", "trigger": "manual", "order": 1, "name": { "en": "Checked", "ar": "دقق" } },
            { "code": "FILED", "from": "FILE", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Filed", "ar": "حفظ" } }
          ]
        }
        """;

    /// <summary>A desk that gives its tasks out in turn.</summary>
    private const string Rotation = """
        {
          "schemaVersion": 1,
          "key": "buying.rotation",
          "owner": "buying",
          "name": { "en": "Rotation", "ar": "تناوب" },
          "queues": [
            { "code": "DESK", "name": { "en": "Desk", "ar": "مكتب" }, "audience": { "groups": ["CLERKS"] },
              "distribution": "roundRobin", "capacityPerPerson": 10 } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "ANSWER", "kind": "task", "name": { "en": "Answer", "ar": "رد" },
              "task": { "title": { "en": "Answer the request", "ar": "الرد على الطلب" }, "queue": "DESK" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "ANSWER", "trigger": "automatic", "order": 1 },
            { "code": "ANSWERED", "from": "ANSWER", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Answered", "ar": "أجيب" } }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Ali = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid Badr = Guid.Parse("b0000000-0000-0000-0000-000000000002");
    private static readonly Guid Carim = Guid.Parse("c0000000-0000-0000-0000-000000000003");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 13, 5, 0, 0, TimeSpan.Zero));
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
            // A pass tries two tasks of a queue, so that a test fills a batch with three.
            ["Workflow:Distribution:BatchPerQueue"] = "2",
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

        foreach (var clerk in new[] { Ali, Badr, Carim })
        {
            var record = new PersonRecord("buying", clerk, null, [("CLERKS", "*")], []);
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);
        }

        foreach (var document in new[] { Intake, Rotation })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
            Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_push_queue_keeps_the_loads_even_and_a_task_with_nobody_free_waits_for_the_round()
    {
        // Six deliveries: each clerk gets one, then each a second. Nobody holds a third.
        var holders = new List<Guid?>();
        for (var number = 1; number <= 6; number++)
        {
            holders.Add((await TaskOf(await Start("buying.intake", $"D-{number}"))).Assignee);
        }

        Assert.Equal([Ali, Badr, Carim, Ali, Badr, Carim], holders);

        // The seventh finds everyone at the limit: it stays Ready, and a clerk at the limit cannot take it either.
        var seventh = await Start("buying.intake", "D-7");
        var waiting = await TaskOf(seventh);
        Assert.Equal(("Ready", (Guid?)null), (waiting.Status, waiting.Assignee));
        Assert.Equal(0, await Rounds().DistributeAsync(default));
        Assert.Equal(WorkflowErrors.Task.CapacityReached, Assert.Single((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(waiting.Id, Badr, default))).Errors));

        var queue = Assert.Single(await In(services => services.GetRequiredService<TaskService>().QueuesAsync(default)), row => row.Code == "INTAKE");
        Assert.Equal(("buying.intake", "ShortestQueue", 2, 1, 6), (queue.DefinitionKey, queue.Distribution, queue.CapacityPerPerson, queue.Ready, queue.Held));
        Assert.Equal(7, (await In(services => services.GetRequiredService<TaskService>().OpenAsync("buying.intake", "INTAKE", 50, default))).Count);
        Assert.Empty(await In(services => services.GetRequiredService<TaskService>().OpenAsync("buying.intake", "NOWHERE", 50, default)));

        // Badr finishes a check: the round gives him the task that waited.
        var first = (await Mine(Badr)).OrderBy(task => task.CreatedAtUtc).First();
        Assert.True((await Complete(first.Id, Badr, "CHECKED")).IsSuccess);
        Assert.Equal(1, await Rounds().DistributeAsync(default));
        Assert.Equal(Badr, (await TaskOf(seventh)).Assignee);
        Assert.Equal(0, await Rounds().DistributeAsync(default));
    }

    [Fact]
    public async Task A_later_task_goes_back_to_who_did_the_earlier_work()
    {
        var id = await Start("buying.intake", "D-1");
        var check = await TaskOf(id);
        Assert.Equal(Ali, check.Assignee);

        // An administrator gives the check to Carim; Carim does it, so the filing is Carim's as well.
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ReassignAsync(check.Id, Requester, Carim, "Ali is away", default))).IsSuccess);
        Assert.True((await Complete(check.Id, Carim, "CHECKED")).IsSuccess);
        var file = await TaskOf(id);
        Assert.Equal(("FILE", "Reserved", (Guid?)Carim), (file.Step, file.Status, file.Assignee));
        Assert.True((await Complete(file.Id, Carim, "FILED")).IsSuccess);
        Assert.Equal("Completed", (await In(services => services.GetRequiredService<CaseService>().GetAsync(id, Requester, default))).Value.Status);
    }

    [Fact]
    public async Task A_round_robin_queue_gives_its_tasks_out_in_turn()
    {
        var holders = new List<Guid?>();
        for (var number = 1; number <= 5; number++)
        {
            holders.Add((await TaskOf(await Start("buying.rotation", $"Q-{number}"))).Assignee);
        }

        Assert.Equal([Ali, Badr, Carim, Ali, Badr], holders);

        // Ali answers both of his at once: the turn is still Carim's, whoever holds less.
        foreach (var task in await Mine(Ali))
        {
            Assert.True((await Complete(task.Id, Ali, "ANSWERED")).IsSuccess);
        }

        Assert.Equal(Carim, (await TaskOf(await Start("buying.rotation", "Q-6"))).Assignee);
    }

    [Fact]
    public async Task A_released_task_of_a_push_queue_is_given_out_again()
    {
        // Ali holds the check of the first delivery. He gives it back: it goes to a colleague who is free, not to him.
        var first = await Start("buying.intake", "D-1");
        Assert.Equal(Ali, (await TaskOf(first)).Assignee);
        Assert.True((await Release((await TaskOf(first)).Id, Ali)).IsSuccess);
        var again = await TaskOf(first);
        Assert.Equal("Reserved", again.Status);
        Assert.Contains(again.Assignee, new Guid?[] { Badr, Carim });

        // Five more deliveries: every clerk holds two, the limit of the queue.
        for (var number = 2; number <= 6; number++)
        {
            await Start("buying.intake", $"D-{number}");
        }

        Assert.All(new[] { Ali, Badr, Carim }, clerk => Assert.Equal(2, Mine(clerk).GetAwaiter().GetResult().Count));

        // Ali gives one back and nobody else is free: it waits, and the round gives it out, here to the one free person.
        var mine = (await Mine(Ali))[0];
        Assert.True((await Release(mine.Id, Ali)).IsSuccess);
        var waiting = (await In(services => services.GetRequiredService<TaskService>().GetAsync(mine.Id, Ali, default))).Value;
        Assert.Equal(("Ready", (Guid?)null), (waiting.Status, waiting.Assignee));
        Assert.Equal(1, await Rounds().DistributeAsync(default));
        Assert.Equal(Ali, (await In(services => services.GetRequiredService<TaskService>().GetAsync(mine.Id, Ali, default))).Value.Assignee);
    }

    [Fact]
    public async Task A_queue_whose_tasks_find_nobody_takes_no_turn_from_another_queue()
    {
        // A second desk with one person, who holds one task at most.
        var dana = Guid.Parse("d0000000-0000-0000-0000-000000000004");
        var packer = new PersonRecord("buying", dana, null, [("PACKERS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(packer, default))).IsSuccess);
        var returns = Rotation
            .Replace("\"buying.rotation\"", "\"buying.returns\"", StringComparison.Ordinal)
            .Replace("\"DESK\"", "\"RETURNS\"", StringComparison.Ordinal)
            .Replace("\"CLERKS\"", "\"PACKERS\"", StringComparison.Ordinal)
            .Replace("\"capacityPerPerson\": 10", "\"capacityPerPerson\": 1", StringComparison.Ordinal);
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(returns, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);

        // The intake desk is full: six deliveries are held and three wait, more than a pass tries, older than the rest.
        var deliveries = new List<Guid>();
        for (var number = 1; number <= 9; number++)
        {
            deliveries.Add(await Start("buying.intake", $"D-{number}"));
        }

        // The returns desk: Dana holds the first return and the second waits for her.
        var first = await Start("buying.returns", "R-1");
        var second = await Start("buying.returns", "R-2");
        Assert.Equal(dana, (await TaskOf(first)).Assignee);
        Assert.Null((await TaskOf(second)).Assignee);
        Assert.Equal(0, await Rounds().DistributeAsync(default));

        // Dana is free. The pass reaches her return although the intake desk still has a full batch that finds nobody.
        Assert.True((await Complete((await TaskOf(first)).Id, dana, "ANSWERED")).IsSuccess);
        Assert.Equal(1, await Rounds().DistributeAsync(default));
        Assert.Equal(dana, (await TaskOf(second)).Assignee);

        // And the intake desk goes on from its head when a clerk is free: the oldest waiting delivery is the next.
        var done = (await Mine(Badr)).OrderBy(task => task.CreatedAtUtc).First();
        Assert.True((await Complete(done.Id, Badr, "CHECKED")).IsSuccess);
        var given = 0;
        for (var pass = 0; pass < 3 && given == 0; pass++)
        {
            given = await Rounds().DistributeAsync(default);
        }

        Assert.Equal(1, given);
        Assert.Equal(Badr, (await TaskOf(deliveries[6])).Assignee);
    }

    private Task<BB.Domain.Result<TaskDto>> Release(Guid taskId, Guid person) =>
        In(services => services.GetRequiredService<TaskService>().ReleaseAsync(taskId, person, default));

    private WorkerRounds Rounds() => _app.Services.GetRequiredService<WorkerRounds>();

    private Task<IReadOnlyList<TaskDto>> Mine(Guid person) =>
        In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Mine, person, 50, default));

    private Task<BB.Domain.Result<TaskDto>> Complete(Guid taskId, Guid person, string action) =>
        In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, person, new ActionInput(action, null, null, null), default));

    private async Task<TaskDto> TaskOf(Guid caseId)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return Assert.Single(found.Value.Tasks);
    }

    private async Task<Guid> Start(string definitionKey, string businessKey)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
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
