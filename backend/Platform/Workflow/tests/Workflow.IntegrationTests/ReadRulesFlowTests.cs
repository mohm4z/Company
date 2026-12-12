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

    /// <summary>An order only the clerks may open.</summary>
    private const string Guarded = """
        {
          "schemaVersion": 1,
          "key": "buying.guarded",
          "owner": "buying",
          "name": { "en": "Guarded order", "ar": "طلب محمي" },
          "access": { "start": { "groups": ["CLERKS"] } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "HOLD", "kind": "wait", "name": { "en": "Hold", "ar": "انتظار" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "HOLD", "trigger": "automatic", "order": 1 },
            { "code": "RELEASE", "from": "HOLD", "to": "DONE", "trigger": "timer", "order": 1, "wait": "P1D" }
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

        foreach (var document in new[] { Checked, Guarded, SampleDocuments.SignOff })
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
    public async Task A_second_start_on_a_business_key_shows_the_case_only_to_who_may_read_it()
    {
        var id = await Start("buying.checked", "C-1");

        // The starter and a candidate of its task may read the case: a repeat answers it.
        foreach (var reader in new[] { Requester, Clerk })
        {
            var again = await Again("buying.checked", "C-1", reader);
            Assert.True(again.IsSuccess, string.Join("; ", again.Errors));
            Assert.Equal((id, false), (again.Value.Case.Id, again.Value.Created));
        }

        // A stranger learns that the key is taken, and nothing of the case.
        Assert.Equal(WorkflowErrors.Case.AlreadyOpen, Assert.Single((await Again("buying.checked", "C-1", Stranger)).Errors));
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));

        _permissions.Set(CaseService.ReadAllPermission);
        Assert.Equal(id, (await Again("buying.checked", "C-1", Stranger)).Value.Case.Id);
    }

    [Fact]
    public async Task A_second_start_passes_the_start_rule_before_anything_is_answered()
    {
        Assert.Equal(WorkflowErrors.Case.StartNotPermitted, Assert.Single((await Again("buying.guarded", "G-1", Requester)).Errors));
        var opened = await Again("buying.guarded", "G-1", Clerk);
        Assert.True(opened.IsSuccess && opened.Value.Created, string.Join("; ", opened.Errors));

        // The case is open now. Who may not start is told so, exactly as before it was open.
        foreach (var person in new[] { Requester, Auditor, Stranger })
        {
            Assert.Equal(WorkflowErrors.Case.StartNotPermitted, Assert.Single((await Again("buying.guarded", "G-1", person)).Errors));
        }

        Assert.False((await Again("buying.guarded", "G-1", Clerk)).Value.Created);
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

    // ---- one set of grants: what the list shows is what opens (review round 1, F-022) ----------------------------

    [Fact]
    public async Task A_person_the_definition_names_finds_in_the_list_what_opens_by_its_id()
    {
        await Publish(Order("buying.named", $$"""{ "users": ["{{Auditor}}"] }"""));
        var id = await Start("buying.named", "N-1");

        Assert.True(await Reads(id, Auditor));
        Assert.Equal([id], await Listed(Auditor, mine: false));
        Assert.False(await Reads(id, Stranger));
        Assert.Empty(await Listed(Stranger, mine: false));
    }

    [Fact]
    public async Task A_candidate_who_never_acted_reads_the_case_only_while_its_task_is_open()
    {
        var other = Guid.Parse("c2222222-2222-2222-2222-222222222222");
        var second = new PersonRecord("buying", other, null, [("CLERKS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(second, default))).IsSuccess);
        var id = await Start("buying.checked", "C-1");

        // Both clerks may take the task: both read the case, in the list and by its id.
        Assert.True(await Reads(id, other));
        Assert.Equal([id], await Listed(other, mine: false));

        var task = Assert.Single((await Case(id, Clerk)).Value.Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        Assert.Equal(await Reads(id, other), (await Listed(other, mine: false)).Contains(id));
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Clerk, new ActionInput("FINISH", null, null, null), default))).IsSuccess);

        // The task is closed. Who did it keeps the case; who only could have taken it does not, on any path.
        Assert.True(await Reads(id, Clerk));
        Assert.Equal([id], await Listed(Clerk, mine: false));
        Assert.True((await Task(task.Id, Clerk)).IsSuccess);
        Assert.True((await History(id, Clerk)).IsSuccess);

        Assert.False(await Reads(id, other));
        Assert.Empty(await Listed(other, mine: false));
        Assert.Equal(WorkflowErrors.Task.NotFound, Assert.Single((await Task(task.Id, other)).Errors));
        Assert.Equal(WorkflowErrors.Case.NotFound, Assert.Single((await History(id, other)).Errors));
    }

    [Fact]
    public async Task The_manager_of_the_starter_reads_the_cases_of_their_people_in_the_list_and_by_id()
    {
        var manager = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
        var requester = new PersonRecord("buying", Requester, null, [], [("line", manager)]);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(requester, default))).IsSuccess);
        await Publish(Order("buying.team", """{ "managerOf": "starter" }"""));
        var id = await Start("buying.team", "T-1");

        Assert.True(await Reads(id, manager));
        Assert.Equal([id], await Listed(manager, mine: false));

        // Someone who manages nobody of that case reads none of it.
        Assert.False(await Reads(id, Auditor));
        Assert.Empty(await Listed(Auditor, mine: false));
    }

    [Fact]
    public async Task A_read_rule_that_needs_the_data_of_one_case_is_refused()
    {
        var rule = """{ "users": [{ "$": "vars.reviewer" }], "managerOf": { "of": { "$": "vars.reviewer" } } }""";

        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(Order("buying.by-data", rule), null, Requester, default));

        // The case list asks the rule of no one case, so the rule may not read one.
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.Contains(imported.Value.Findings, finding => finding.Code == "WF011" && finding.Path.EndsWith("access.read.users", StringComparison.Ordinal));
        Assert.Contains(imported.Value.Findings, finding => finding.Code == "WF011" && finding.Path.EndsWith("access.read.managerOf", StringComparison.Ordinal));
        Assert.False((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    /// <summary>The checked order under another key, with the read rule a test asks for.</summary>
    private static string Order(string key, string read) =>
        Checked.Replace("\"buying.checked\"", $"\"{key}\"", StringComparison.Ordinal)
            .Replace("""{ "groups": ["AUDITORS"] }""", read, StringComparison.Ordinal);

    private async Task Publish(string document)
    {
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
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

    private Task<BB.Domain.Result<Workflow.Application.Models.StartedCaseDto>> Again(string definitionKey, string businessKey, Guid person) =>
        In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput(definitionKey, businessKey, null, null, null, person, null), default));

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
