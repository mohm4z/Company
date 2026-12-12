using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Who may read a case: its starter, the people with work in it, the people its definition names, and whoever has
/// the permission for every case. Anyone else is answered as if the case did not exist.
/// </summary>
public sealed class ReadRulesFlowTests : IAsyncLifetime
{
    /// <summary>An order a clerk checks; the auditors of the buying system may read every case of it.</summary>
    private const string Checked = """
        {
          "schemaVersion": 1,
          "key": "buying.checked",
          "owner": "buying",
          "name": { "en": "Checked order", "ar": "طلب مدقق" },
          "access": { "read": { "groups": ["AUDITORS"] } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
              "task": { "title": { "en": "Check the order", "ar": "تدقيق الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "FINISH", "from": "CHECK", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Finish", "ar": "إنهاء" } }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");
    private static readonly Guid Auditor = Guid.Parse("a1111111-1111-1111-1111-111111111111");
    private static readonly Guid Stranger = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
    private readonly GrantedPermissions _permissions = new();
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
        builder.Services.AddScoped<ICallerPermissions>(_ => _permissions);
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        foreach (var (person, group) in new[] { (Clerk, "CLERKS"), (Auditor, "AUDITORS") })
        {
            var record = new PersonRecord("buying", person, null, [(group, "*")], []);
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);
        }

        foreach (var document in new[] { Checked, SampleDocuments.SignOff })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
            Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
        }
    }

    [Fact]
    public async Task A_legacy_candidate_uses_the_pinned_rule_and_the_original_case_scope()
    {
        var document = Checked.Replace("buying.checked", "buying.scoped", StringComparison.Ordinal)
            .Replace("\"groups\": [\"CLERKS\"]", "\"groups\": [\"CLERKS\"], \"scoped\": true", StringComparison.Ordinal);
        var draft = await In(s => s.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True((await In(s => s.GetRequiredService<DefinitionService>().PublishAsync(draft.Value.Definition.Id, Requester, default))).IsSuccess);
        var started = await In(s => s.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.scoped", "legacy", "north", null, null, Requester, null), default));
        var id = started.Value.Case.Id;
        var taskId = Assert.Single(started.Value.Case.Tasks).Id;
        await In(async s =>
        {
            var db = s.GetRequiredService<WorkflowDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM TASK_CANDIDATES WHERE TASK_ID = {taskId}");
            return await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO TASK_CANDIDATES (TASK_ID,KIND,VALUE,SCOPE_RESOLVED) VALUES ({taskId},'Group','buying:CLERKS',0)");
        });
        foreach (var (scope, allowed) in new[] { ("south", false), ("north", true), ("*", true) })
        {
            var person = new PersonRecord("buying", Clerk, null, [("CLERKS", scope)], []);
            Assert.True((await In(s => s.GetRequiredService<DirectoryService>().UpsertAsync(person, default))).IsSuccess);
            Assert.Equal(allowed, await Reads(id, Clerk));
            var tasks = await In(s => s.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Clerk, 10, default));
            Assert.Equal(allowed, tasks.Any(task => task.Id == taskId));
        }
    }

    [Fact]
    public async Task Duplicate_start_hides_an_unreadable_case_and_replays_it_for_the_starter()
    {
        var id = await Start("buying.checked", "read-replay");
        var retry = new StartCaseInput("buying.checked", "read-replay", null, null, null, Stranger, null);
        var hidden = await In(services => services.GetRequiredService<CaseService>().StartAsync(retry, default));
        Assert.Equal(WorkflowErrors.Case.NotFound, Assert.Single(hidden.Errors));
        var allowed = await In(services => services.GetRequiredService<CaseService>().StartAsync(retry with { Starter = Requester }, default));
        Assert.True(allowed.IsSuccess);
        Assert.False(allowed.Value.Created);
        Assert.Equal(id, allowed.Value.Case.Id);
    }

    [Fact]
    public async Task Only_the_owning_client_can_change_this_case()
    {
        var id = await Start("buying.checked", "owned");
        var rejected = await In(services => services.GetRequiredService<CaseService>().CancelAsync(id, "close", null, "unrelated", default));
        Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(rejected.Errors));
        Assert.Equal("Running", (await Case(id, Requester)).Value.Status);
        var allowed = await In(services => services.GetRequiredService<CaseService>().CancelAsync(id, "close", null, "buying", default));
        Assert.True(allowed.IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_case_is_read_by_its_starter_by_who_works_in_it_and_by_who_the_definition_names()
    {
        var id = await Start("buying.checked", "C-1");

        Assert.True(await Reads(id, Requester));
        Assert.True(await Reads(id, Clerk));
        Assert.True(await Reads(id, Auditor));

        // Anyone else is told the case does not exist: its record and its task as well.
        Assert.False(await Reads(id, Stranger));
        Assert.False(await Reads(id, null));
        Assert.Equal(WorkflowErrors.Case.NotFound, Assert.Single((await History(id, Stranger)).Errors));
        var task = Assert.Single((await Case(id, Clerk)).Value.Tasks);
        Assert.Equal(WorkflowErrors.Task.NotFound, Assert.Single((await Task(task.Id, Stranger)).Errors));
        Assert.True((await Task(task.Id, Clerk)).IsSuccess);
        Assert.True((await Task(task.Id, Auditor)).IsSuccess);
        Assert.Empty((await Task(task.Id, Auditor)).Value.Actions);

        // Who did the work still reads the case when it is closed.
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Clerk, new ActionInput("FINISH", null, null, null), default))).IsSuccess);
        Assert.Equal("Completed", (await Case(id, Clerk)).Value.Status);
        Assert.True((await History(id, Clerk)).IsSuccess);
        Assert.False(await Reads(id, Stranger));
    }

    [Fact]
    public async Task A_definition_that_names_no_reader_is_read_by_its_people_only()
    {
        var id = await Start("buying.sign-off", "S-1");

        Assert.True(await Reads(id, Requester));
        Assert.True(await Reads(id, Clerk));
        Assert.False(await Reads(id, Auditor));

        // The permission for every case reads it, with a person or without one.
        _permissions.Set(CaseService.ReadAllPermission);
        Assert.True(await Reads(id, Auditor));
        Assert.True(await Reads(id, null));
        Assert.True((await History(id, null)).IsSuccess);
    }

    [Fact]
    public async Task The_list_shows_each_person_the_cases_they_may_read()
    {
        var first = await Start("buying.checked", "C-1");
        var second = await Start("buying.sign-off", "S-1");

        Assert.Equal([second, first], await Listed(Requester, mine: false));
        Assert.Equal([second, first], await Listed(Requester, mine: true));
        Assert.Equal([second, first], await Listed(Clerk, mine: false));
        Assert.Empty(await Listed(Clerk, mine: true));
        Assert.Equal([first], await Listed(Auditor, mine: false));
        Assert.Empty(await Listed(Stranger, mine: false));
        Assert.Empty(await Listed(null, mine: false));

        _permissions.Set(CaseService.ReadAllPermission);
        Assert.Equal([second, first], await Listed(Stranger, mine: false));
        Assert.Equal([second, first], await Listed(null, mine: false));
        Assert.Empty(await Listed(Stranger, mine: true));
    }

    private async Task<bool> Reads(Guid id, Guid? reader) => (await Case(id, reader)).IsSuccess;

    private Task<BB.Domain.Result<Workflow.Application.Models.CaseDto>> Case(Guid id, Guid? reader) =>
        In(services => services.GetRequiredService<CaseService>().GetAsync(id, reader, default));

    private Task<BB.Domain.Result<IReadOnlyList<Workflow.Application.Models.HistoryDto>>> History(Guid id, Guid? reader) =>
        In(services => services.GetRequiredService<CaseService>().HistoryAsync(id, reader, default));

    private Task<BB.Domain.Result<Workflow.Application.Models.TaskDto>> Task(Guid id, Guid reader) =>
        In(services => services.GetRequiredService<TaskService>().GetAsync(id, reader, default));

    private async Task<List<Guid>> Listed(Guid? reader, bool mine) =>
        [.. (await In(services => services.GetRequiredService<CaseService>().ListAsync(reader, mine, 50, default))).Select(@case => @case.Id)];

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
