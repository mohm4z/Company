using System.Text;
using System.Text.Json;
using BB.Messaging;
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
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The limits on size (docs/WORKFLOW-PLAN.md §5.2, §6.7): the data of a case, the data an event carries and a
/// definition document each have a size the service agrees to keep. What is larger is refused before anything is
/// saved, so no event is ever stored that the broker would refuse. Through the real host over a real database.
/// </summary>
public sealed class DataLimitsFlowTests : IAsyncLifetime
{
    private const int MaxDataBytes = 2000;
    private const int MaxEventDataBytes = 1500;

    /// <summary>A case that keeps what it is told and waits.</summary>
    private const string Keep = """
        {
          "schemaVersion": 1,
          "key": "stores.keep",
          "owner": "stores",
          "name": { "en": "Keep", "ar": "حفظ" },
          "variables": { "note": { "type": "string" }, "more": { "type": "string" } },
          "messages": [ { "name": "done" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "WAIT", "kind": "wait", "name": { "en": "Wait", "ar": "انتظار" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "WAIT", "trigger": "automatic", "order": 1 },
            { "code": "FINISH", "from": "WAIT", "to": "DONE", "trigger": "message", "order": 1, "message": "done" }
          ]
        }
        """;

    /// <summary>A case that hands its note to a job: the note leaves the service inside the JobCreated event.</summary>
    private const string Send = """
        {
          "schemaVersion": 1,
          "key": "stores.send",
          "owner": "stores",
          "name": { "en": "Send", "ar": "إرسال" },
          "variables": { "note": { "type": "string" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "SEND", "kind": "job", "name": { "en": "Send", "ar": "إرسال" },
              "job": { "type": "stores.send", "input": { "text": { "$": "vars.note" } } } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "SEND", "trigger": "automatic", "order": 1 },
            { "code": "SENT", "from": "SEND", "to": "DONE", "trigger": "jobCompleted", "order": 1 }
          ]
        }
        """;

    private static readonly Guid Importer = Guid.Parse("11111111-1111-1111-1111-111111111111");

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
            ["Workflow:Engine:MaxDataBytes"] = MaxDataBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Workflow:Engine:MaxEventDataBytes"] = MaxEventDataBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Workflow:Engine:MaxDefinitionBytes"] = "4000",
        });
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        foreach (var document in new[] { Keep, Send })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Importer, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Importer, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Variables_larger_than_a_case_may_hold_are_refused_before_they_are_read()
    {
        var refused = await Start("stores.keep", "K-1", Note(new string('x', MaxDataBytes)));

        Assert.Equal(WorkflowErrors.Case.VariablesInvalid, Assert.Single(refused.Errors));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
    }

    [Fact]
    public async Task A_write_that_leaves_the_case_too_large_is_a_data_error_and_keeps_nothing()
    {
        var started = await Start("stores.keep", "K-1", Note(new string('x', 1200)));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var caseId = started.Value.Case.Id;

        // The update fits on its own; together with what the case already holds it does not.
        var more = "{\"more\":\"" + new string('y', 1200) + "\"}";
        var refused = await In(services => services.GetRequiredService<CaseService>().SetVariablesAsync(caseId, more, null, null, default));

        var error = Assert.Single(refused.Errors);
        Assert.Equal(WorkflowErrors.Action.DataError.Code, error.Code);
        Assert.StartsWith("DataTooLarge: ", error.Message, StringComparison.Ordinal);
        var kept = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.SingleAsync());
        Assert.DoesNotContain("more", kept.Data, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(kept.Data) <= MaxDataBytes);
        // The case says what happened to it.
        Assert.Equal("DataTooLarge", await In(services => services.GetRequiredService<WorkflowDbContext>().Incidents.Select(incident => incident.Cause).SingleAsync()));
    }

    [Fact]
    public async Task Data_too_large_for_its_event_never_reaches_the_outbox()
    {
        // Small in the case, large in the event: inside an event every quote is written as six bytes.
        var quotes = new string('"', 250);
        var note = JsonSerializer.Serialize(new { note = quotes });
        Assert.True(Encoding.UTF8.GetByteCount(note) <= MaxDataBytes);
        // The outbox already holds what the definitions told when they were published.
        var before = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>().CountAsync());

        var refused = await Start("stores.send", "S-1", note);

        var error = Assert.Single(refused.Errors);
        Assert.Equal(WorkflowErrors.Action.DataError.Code, error.Code);
        Assert.StartsWith("DataTooLarge: ", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
        Assert.Equal(before, await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>().CountAsync()));

        // The same case with a note that fits is started, and its job is told.
        Assert.True((await Start("stores.send", "S-1", Note("ready"))).IsSuccess);
        var sent = await In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .OrderBy(row => row.Id).Skip(before).Select(row => new { row.EventType, row.Payload }).ToListAsync());
        Assert.Contains(sent, row => row.EventType == "JobCreated");
        Assert.All(sent, row => Assert.True(Encoding.UTF8.GetByteCount(row.Payload) <= MaxEventDataBytes + 4096));
    }

    [Theory]
    [InlineData("plain text")]
    [InlineData("{\"a\":\"b\",\"c\":[1,2,3]}")]
    [InlineData("نص عربي مع \"اقتباس\" و <وسم> & علامة")]
    [InlineData("back\\slash and \u0001 control and 😀")]
    public void The_size_measured_for_an_event_is_the_size_the_outbox_writes(string text)
    {
        var written = JsonSerializer.Serialize(text, MessageHeaders.JsonOptions);

        Assert.Equal(Encoding.UTF8.GetByteCount(written) - 2, CaseRunner.WireSize(text));
    }

    [Fact]
    public async Task A_message_payload_and_a_job_result_larger_than_a_case_may_hold_are_refused()
    {
        var started = await Start("stores.send", "S-1", Note("ready"));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var jobId = await In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.Select(job => job.Id).SingleAsync());
        var large = "{\"text\":\"" + new string('x', MaxDataBytes) + "\"}";

        var result = await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, large, null, default));
        var message = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "done", null, "stores.keep", "K-1", null, large, null, null), default));

        Assert.Equal(WorkflowErrors.Job.ResultInvalid, Assert.Single(result.Errors));
        Assert.Equal(WorkflowErrors.Message.PayloadInvalid, Assert.Single(message.Errors));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync()));
        Assert.Equal(CaseStatus.Running, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.Select(c => c.Status).SingleAsync()));
    }

    [Fact]
    public async Task A_definition_document_larger_than_the_limit_is_refused()
    {
        var large = Keep.Replace("\"Keep\"", "\"" + new string('K', 4000) + "\"", StringComparison.Ordinal);

        var refused = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(large, null, Importer, default));

        Assert.Equal(WorkflowErrors.Definition.Invalid.Code, Assert.Single(refused.Errors).Code);
        Assert.Equal(2, await In(services => services.GetRequiredService<WorkflowDbContext>().Definitions.CountAsync()));
    }

    private static string Note(string text) => JsonSerializer.Serialize(new { note = text });

    private Task<BB.Domain.Result<Application.Models.StartedCaseDto>> Start(string definition, string businessKey, string variables) =>
        In(services => services.GetRequiredService<CaseService>().StartAsync(new StartCaseInput(definition, businessKey, null, null, variables, null, null), default));

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
