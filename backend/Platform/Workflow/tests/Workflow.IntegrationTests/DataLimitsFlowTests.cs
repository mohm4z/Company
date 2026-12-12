using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The limit of the case data holds at the door for what never passes through the case (F-028): the result of a job
/// and the payload of a message are stored, parked and published on their own, so they are measured when they come.
/// </summary>
public sealed class DataLimitsFlowTests : IAsyncLifetime
{
    private const int MaxDataBytes = 2000;

    /// <summary>A case that waits for a message.</summary>
    private const string Keep = """
        {
          "schemaVersion": 1,
          "key": "stores.keep",
          "owner": "stores",
          "name": { "en": "Keep", "ar": "حفظ" },
          "variables": { "note": { "type": "string" } },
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

    /// <summary>A case that hands its note to a job.</summary>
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
            Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Importer, default))).IsSuccess);
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_job_result_and_a_message_payload_larger_than_a_case_may_hold_are_refused()
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("stores.send", "S-1", null, null, "{\"note\":\"ready\"}", null, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var jobId = await In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.Select(job => job.Id).SingleAsync());
        var large = "{\"text\":\"" + new string('x', MaxDataBytes) + "\"}";

        // Before: both were accepted. The result was stored with its job and the payload kept for a case to come.
        var result = await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, large, null, default));
        var message = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "done", null, "stores.keep", "K-1", null, large, null, null), default));

        Assert.Equal(WorkflowErrors.Job.ResultInvalid, Assert.Single(result.Errors));
        Assert.Equal(WorkflowErrors.Message.PayloadInvalid, Assert.Single(message.Errors));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync()));
        Assert.Equal(CaseStatus.Running, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.Select(c => c.Status).SingleAsync()));

        // A result that fits ends the job and the case.
        Assert.True((await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, "{\"text\":\"sent\"}", null, default))).IsSuccess);
        Assert.Equal(CaseStatus.Completed, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.Select(c => c.Status).SingleAsync()));
    }

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
