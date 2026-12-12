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
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// The life of a definition (docs/WORKFLOW-PLAN.md §5.9): a document is imported as a draft, an unchanged one creates
/// nothing, a publication retires the version that was live and says so, and a retired version takes no new case.
/// </summary>
public sealed class DefinitionLifecycleFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Ali = Guid.Parse("a0000000-0000-0000-0000-000000000001");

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
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Reimport_of_an_unchanged_document_creates_no_version()
    {
        // The pipeline of a system imports on every run. A draft that waits with this very document is answered.
        var draft = await Import(Order("Review the order"));
        Assert.Equal((1, "Draft"), (draft.Version, draft.Status));
        Assert.Equal(draft.Id, (await Import(Order("Review the order"))).Id);

        // So is the live version, once the document is the live one; the layout of the designer is no change.
        Assert.True((await Publish(draft.Id)).IsSuccess);
        var again = await Import(Order("Review the order"));
        Assert.Equal((draft.Id, "Published"), (again.Id, again.Status));
        Assert.Single(await Versions("buying.order"));

        // A changed document is the next version, and the document of a retired version comes back as a new one.
        var second = await Import(Order("Check the order"));
        Assert.Equal((2, "Draft"), (second.Version, second.Status));
        Assert.True((await Publish(second.Id)).IsSuccess);
        var third = await Import(Order("Review the order"));
        Assert.Equal((3, "Draft"), (third.Version, third.Status));
        Assert.Equal(3, (await Versions("buying.order")).Count);
    }

    [Fact]
    public async Task A_publication_retires_the_live_version_and_says_so()
    {
        var first = await Import(Order("Review the order"));
        Assert.True((await Publish(first.Id)).IsSuccess);
        Assert.Empty(await Sent("DefinitionRetired"));

        var second = await Import(Order("Check the order"));
        Assert.True((await Publish(second.Id)).IsSuccess);

        var versions = await Versions("buying.order");
        Assert.Equal(["Retired", "Published"], versions.OrderBy(version => version.Version).Select(version => version.Status));

        // The version that gave way is announced on the topic of the definitions, under the key of the definition.
        var retired = Assert.Single(await Sent("DefinitionRetired"));
        Assert.Equal(("workflow.definitions.v1", "buying.order"), (retired.Topic, retired.MessageKey));
        Assert.Contains(first.Id.ToString("D"), retired.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, (await Sent("DefinitionPublished")).Count);
    }

    [Fact]
    public async Task Retire_leaves_running_cases_and_refuses_new_starts()
    {
        var order = await Import(Order("Review the order"));

        // Only a published version is retired.
        Assert.Equal(WorkflowErrors.Definition.NotPublished, Assert.Single((await Retire(order.Id)).Errors));
        Assert.Equal(WorkflowErrors.Definition.NotFound, Assert.Single((await Retire(Guid.NewGuid())).Errors));

        Assert.True((await Publish(order.Id)).IsSuccess);
        var started = await Start("PO-1");
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));

        var retired = await Retire(order.Id);
        Assert.True(retired.IsSuccess, string.Join("; ", retired.Errors));
        Assert.Equal("Retired", retired.Value.Status);
        var sent = Assert.Single(await Sent("DefinitionRetired"));
        Assert.Contains(order.Id.ToString("D"), sent.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkflowErrors.Definition.NotPublished, Assert.Single((await Retire(order.Id)).Errors));

        // The case that runs on it goes on to its end.
        var caseId = started.Value.Case.Id;
        var task = Assert.Single((await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default))).Value.Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Ali, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Ali, new ActionInput("APPROVE", null, null, null), default))).IsSuccess);
        Assert.Equal("Completed", (await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default))).Value.Status);

        // No case starts on a key that has no live version.
        Assert.Equal(WorkflowErrors.Definition.NotFound, Assert.Single((await Start("PO-2")).Errors));
    }

    [Fact]
    public async Task Two_publishes_of_one_scope_leave_one_published()
    {
        var first = await Import(Order("Review the order"));
        Assert.True((await Publish(first.Id)).IsSuccess);
        var second = await Import(Order("Check the order"));
        var third = await Import(Order("Verify the order"));

        // A request has read version 1 as the live one, and another request changes that row before it saves (as a
        // publication that retires it does): the row version refuses the late one, and nothing of it is kept.
        await using (var late = _app.Services.CreateAsyncScope())
        {
            Assert.NotNull(await late.ServiceProvider.GetRequiredService<IWorkflowStore>().FindLiveDefinitionAsync("buying.order", "*", default));
            await In(services => services.GetRequiredService<WorkflowDbContext>().Definitions
                .Where(definition => definition.Id == first.Id)
                .ExecuteUpdateAsync(row => row.SetProperty(definition => definition.RowVersion, definition => definition.RowVersion + 1)));

            var refused = await late.ServiceProvider.GetRequiredService<DefinitionService>().PublishAsync(second.Id, Requester, default);
            Assert.Equal(WorkflowErrors.Definition.PublishConflict, Assert.Single(refused.Errors));
        }

        Assert.Equal(["Published", "Draft", "Draft"], await Statuses());
        Assert.Empty(await Sent("DefinitionRetired"));
        Assert.Single(await Sent("DefinitionPublished"));

        // The other lost race: a request saw version 2 while it was a draft, so it retires nothing when that version
        // has gone live meanwhile. The one live slot of the key and scope refuses its own version.
        await using (var late = _app.Services.CreateAsyncScope())
        {
            Assert.NotNull(await late.ServiceProvider.GetRequiredService<IWorkflowStore>().FindDefinitionAsync(second.Id, default));
            Assert.True((await Publish(second.Id)).IsSuccess);

            var refused = await late.ServiceProvider.GetRequiredService<DefinitionService>().PublishAsync(third.Id, Requester, default);
            Assert.Equal(WorkflowErrors.Definition.PublishConflict, Assert.Single(refused.Errors));
        }

        Assert.Equal(["Retired", "Published", "Draft"], await Statuses());
        Assert.Single(await Sent("DefinitionRetired"));
        Assert.Equal(2, (await Sent("DefinitionPublished")).Count);

        async Task<IEnumerable<string>> Statuses() =>
            (await Versions("buying.order")).OrderBy(version => version.Version).Select(version => version.Status);
    }

    [Fact]
    public async Task A_publication_or_a_retirement_can_name_the_version_its_caller_read()
    {
        var draft = await Import(Order("Review the order"));

        // The caller read row version 1; a wrong number means the version changed since and nothing is done.
        var stale = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(draft.Id, Requester, default, draft.RowVersion + 1));
        Assert.Equal(BB.Domain.Concurrency.Conflict, Assert.Single(stale.Errors));
        var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(draft.Id, Requester, default, draft.RowVersion));
        Assert.True(published.IsSuccess, string.Join("; ", published.Errors));

        var late = await In(services => services.GetRequiredService<DefinitionService>().RetireAsync(draft.Id, default, draft.RowVersion));
        Assert.Equal(BB.Domain.Concurrency.Conflict, Assert.Single(late.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().RetireAsync(draft.Id, default, published.Value.RowVersion))).IsSuccess);
    }

    [Fact]
    public async Task A_document_that_breaks_a_rule_is_kept_as_a_draft_with_its_findings()
    {
        // No start step: the shape is right, the rule is broken. The draft is there for its author to repair.
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(NoStart, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.Equal("Draft", imported.Value.Definition.Status);
        Assert.Contains(imported.Value.Findings, finding => finding.Code == "WF002" && finding.Severity == "Error");

        // It is the publication that refuses it, with the same finding.
        var published = await Publish(imported.Value.Definition.Id);
        Assert.Contains(published.Errors, error => error.Code == WorkflowErrors.Definition.Invalid.Code && error.Message.StartsWith("WF002", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_of_another_owner_is_refused_at_import()
    {
        var foreign = Order("Review the order").Replace("\"key\": \"buying.order\"", "\"key\": \"stock.order\"", StringComparison.Ordinal);

        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(foreign, null, Requester, default));

        var error = Assert.Single(imported.Errors);
        Assert.Equal(WorkflowErrors.Definition.Invalid.Code, error.Code);
        Assert.StartsWith("WF001", error.Message, StringComparison.Ordinal);
        Assert.Empty(await Versions("stock.order"));
    }

    [Fact]
    public async Task A_call_names_a_version_that_a_case_can_enter()
    {
        var check = await Import(Check);
        Assert.True((await Publish(check.Id)).IsSuccess);

        // Version 7 of the called definition does not exist: some version of the key being live is not enough.
        var wrong = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(Intake(7), null, Requester, default));
        Assert.True(wrong.IsSuccess, string.Join("; ", wrong.Errors));
        var finding = Assert.Single(wrong.Value.Findings, finding => finding.Severity == "Error");
        Assert.Equal("WF014", finding.Code);
        Assert.EndsWith("call.version", finding.Path, StringComparison.Ordinal);
        Assert.False((await Publish(wrong.Value.Definition.Id)).IsSuccess);

        // A draft is no version a case can enter: version 2 of the called key is imported and not published.
        var draft = await Import(Check.Replace("\"Checked\"", "\"Checked again\"", StringComparison.Ordinal));
        Assert.Equal((2, "Draft"), (draft.Version, draft.Status));
        var early = await Import(Intake(2));
        Assert.False((await Publish(early.Id)).IsSuccess);

        // Version 1 is there and published: the call is accepted, and it stays so when that version is retired later.
        var right = await Import(Intake(1));
        Assert.True((await Publish(right.Id)).IsSuccess);
        Assert.True((await Publish(draft.Id)).IsSuccess);
        Assert.Equal("Retired", (await Versions("buying.check")).Single(version => version.Version == 1).Status);
        var later = await Import(Intake(1).Replace("\"Intake\"", "\"Intake of orders\"", StringComparison.Ordinal));
        Assert.True((await Publish(later.Id)).IsSuccess);
    }

    /// <summary>An order is reviewed, then it is done.</summary>
    private static string Order(string title) => $$"""
        {
          "schemaVersion": 1,
          "key": "buying.order",
          "owner": "buying",
          "name": { "en": "Order", "ar": "طلب" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "REVIEW", "kind": "task", "name": { "en": "Review", "ar": "مراجعة" },
              "task": { "title": { "en": "{{title}}", "ar": "مراجعة الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "REVIEW", "trigger": "automatic", "order": 1 },
            { "code": "APPROVE", "from": "REVIEW", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" } }
          ]
        }
        """;

    /// <summary>The same order without its start step.</summary>
    private const string NoStart = """
        {
          "schemaVersion": 1,
          "key": "buying.loose",
          "owner": "buying",
          "name": { "en": "Loose", "ar": "سائب" },
          "steps": [
            { "code": "REVIEW", "kind": "task", "name": { "en": "Review", "ar": "مراجعة" },
              "task": { "title": { "en": "Review the order", "ar": "مراجعة الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "APPROVE", "from": "REVIEW", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" } }
          ]
        }
        """;

    /// <summary>A check that another definition calls: it begins and it is done.</summary>
    private const string Check = """
        {
          "schemaVersion": 1,
          "key": "buying.check",
          "owner": "buying",
          "name": { "en": "Check", "ar": "فحص" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Checked", "ar": "تم الفحص" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "DONE", "trigger": "automatic", "order": 1 }
          ]
        }
        """;

    /// <summary>An intake that calls one numbered version of the check.</summary>
    private static string Intake(int version) => $$"""
        {
          "schemaVersion": 1,
          "key": "buying.intake",
          "owner": "buying",
          "name": { "en": "Intake", "ar": "استلام" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "call", "name": { "en": "Check", "ar": "فحص" },
              "call": { "definition": "buying.check", "version": {{version}} } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "CHECKED", "from": "CHECK", "to": "DONE", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    private async Task<DefinitionDto> Import(string document)
    {
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        return imported.Value.Definition;
    }

    private Task<BB.Domain.Result<DefinitionDto>> Publish(Guid id) =>
        In(services => services.GetRequiredService<DefinitionService>().PublishAsync(id, Requester, default));

    private Task<BB.Domain.Result<DefinitionDto>> Retire(Guid id) =>
        In(services => services.GetRequiredService<DefinitionService>().RetireAsync(id, default));

    private Task<BB.Domain.Result<StartedCaseDto>> Start(string businessKey) =>
        In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.order", businessKey, null, null, null, Requester, null), default));

    private async Task<IReadOnlyList<DefinitionDto>> Versions(string key) =>
        [.. (await In(services => services.GetRequiredService<DefinitionService>().ListAsync(default))).Where(version => version.Key == key)];

    private Task<List<OutboxMessage>> Sent(string eventType) =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.EventType == eventType).OrderBy(message => message.Id).ToListAsync());

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
