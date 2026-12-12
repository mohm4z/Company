using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// A message a case keeps because its condition did not hold is offered again by the pending pass (F-002). Entering
/// a step offers it; a condition that reads the time comes true while nothing moves the case, so only the pass can.
/// </summary>
public sealed class KeptMessageRoundFlowTests : IAsyncLifetime
{
    /// <summary>A case that takes its message when it is ready, or once its gate has opened.</summary>
    private const string Gate = """
        {
          "schemaVersion": 1,
          "key": "buying.gate",
          "owner": "buying",
          "name": { "en": "Gate", "ar": "بوابة" },
          "variables": { "ready": { "type": "boolean" }, "openAt": { "type": "datetime" } },
          "messages": [ { "name": "go", "payload": { "level": { "type": "string" } }, "whenNotAwaited": "keep", "keepFor": "P7D" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "WAIT", "kind": "wait", "name": { "en": "Wait", "ar": "انتظار" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "WAIT", "trigger": "automatic", "order": 1 },
            { "code": "GO", "from": "WAIT", "to": "DONE", "trigger": "message", "order": 1, "message": "go",
              "condition": { "any": [ { "field": "vars.ready", "op": "eq", "value": true },
                                      { "field": "now", "op": "gte", "valueOf": "vars.openAt" } ] } }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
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
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(Gate, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task The_pending_pass_offers_a_kept_message_whose_time_has_come()
    {
        // The gate opens in an hour. The message comes now: its condition does not hold, and the case keeps it.
        var opens = _clock.GetUtcNow().UtcDateTime.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.gate", "GT-1", null, null, "{\"openAt\":\"" + opens + "\"}", Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;
        var delivered = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "go", null, "buying.gate", "GT-1", null, "{\"level\":\"high\"}", null, null), default));
        Assert.True(delivered.IsSuccess, string.Join("; ", delivered.Errors));
        Assert.Equal("Kept", delivered.Value.Outcome);

        // Too early: the pass offers it, nobody takes it, and nothing of the case is written.
        var before = await Row(id);
        Assert.Equal(0, await Rounds().OfferKeptMessagesAsync(default));
        var after = await Row(id);
        Assert.Equal(("WAIT", before.Version), (after.Step, after.Version));

        // The hour passes and nothing moves the case: no step is entered, so only the pass can offer the message.
        // Before: the pass looked only at messages kept for a business key or deferred for a suspended case.
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await Rounds().OfferKeptMessagesAsync(default));
        var done = await Row(id);
        Assert.Equal((Domain.Cases.CaseStatus.Completed, "DONE"), (done.Status, done.Step));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync(row => row.CaseId == id)));
    }

    private WorkerRounds Rounds() => _app.Services.GetRequiredService<WorkerRounds>();

    private Task<Domain.Cases.WorkflowCase> Row(Guid id) =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking().SingleAsync(row => row.Id == id));

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
