using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Domain;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// What an import keeps (F-024). A document whose shape is right and whose rules are broken is kept as a draft with
/// its findings, for its author to repair, and the publication refuses it. A key under the prefix of another owner
/// is refused at the import: a draft would hold that key against its owner.
/// </summary>
public sealed class DefinitionImportFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");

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
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_document_without_a_start_step_is_kept_as_a_draft_with_its_finding()
    {
        // Before: the import compiled the draft, and a document with no start step failed with an unhandled exception.
        var imported = await Import(Order("buying.loose", "buying", start: false));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.Equal("Draft", imported.Value.Definition.Status);
        Assert.Contains(imported.Value.Findings, finding => finding.Code == "WF002" && finding.Severity == "Error");

        // It is the publication that refuses it, with the same finding.
        var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
        Assert.Contains(published.Errors, error => error.Code == WorkflowErrors.Definition.Invalid.Code && error.Message.StartsWith("WF002", StringComparison.Ordinal));

        // Its author repairs the draft and publishes it.
        var repaired = await In(services => services.GetRequiredService<DefinitionService>().SaveDraftAsync(
            imported.Value.Definition.Id, Order("buying.loose", "buying"), imported.Value.Definition.RowVersion, default));
        Assert.True(repaired.IsSuccess, string.Join("; ", repaired.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    [Fact]
    public async Task A_key_under_the_prefix_of_another_owner_is_refused_at_import_and_stays_free_for_its_owner()
    {
        var foreign = await Import(Order("stock.order", "buying"));

        var error = Assert.Single(foreign.Errors);
        Assert.Equal(WorkflowErrors.Definition.Invalid.Code, error.Code);
        Assert.StartsWith("WF001", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Definitions.CountAsync(definition => definition.Key == "stock.order")));

        // The owner of the prefix imports the key afterwards: nothing holds it.
        var own = await Import(Order("stock.order", "stock"));
        Assert.True(own.IsSuccess, string.Join("; ", own.Errors));
    }

    private static string Order(string key, string owner, bool start = true) => $$"""
        {
          "schemaVersion": 1,
          "key": "{{key}}",
          "owner": "{{owner}}",
          "name": { "en": "Order", "ar": "طلب" },
          "steps": [
            {{(start ? """{ "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },""" : string.Empty)}}
            { "code": "REVIEW", "kind": "task", "name": { "en": "Review", "ar": "مراجعة" },
              "task": { "title": { "en": "Review the order", "ar": "مراجعة الطلب" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            {{(start ? """{ "code": "BEGIN", "from": "START", "to": "REVIEW", "trigger": "automatic", "order": 1 },""" : string.Empty)}}
            { "code": "APPROVE", "from": "REVIEW", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Approve", "ar": "اعتماد" } }
          ]
        }
        """;

    private Task<BB.Domain.Result<Application.Models.DefinitionDetailDto>> Import(string document) =>
        In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
