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
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// The bounds on the work one read or one pass does: the record of a case comes a page at a time, and the retention
/// round deletes a bounded part in each statement, whatever hangs on a closed tree.
/// </summary>
public sealed class WorkBoundsFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");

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
        builder.Services.AddScoped<ICallerPermissions>(_ => new GrantedPermissions(CaseService.ReadAllPermission));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        var clerk = new PersonRecord("buying", Clerk, null, [("CLERKS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(clerk, default))).IsSuccess);
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(SampleDocuments.SignOff, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task The_record_of_a_case_comes_a_page_at_a_time()
    {
        var caseId = await Finish("SO-1");
        var whole = (await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, default))).Value;
        Assert.True(whole.Count >= 4, $"The record has {whole.Count} lines.");
        Assert.Equal(Enumerable.Range(1, whole.Count).Select(number => (long)number), whole.Select(line => line.Seq));

        // Two lines after the first one; then the rest; then nothing, which is an answer and not a missing case.
        var page = (await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, 1, 2, default))).Value;
        Assert.Equal([2L, 3L], page.Select(line => line.Seq));
        var rest = (await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, 3, null, default))).Value;
        Assert.Equal(whole.Skip(3).Select(line => line.Seq), rest.Select(line => line.Seq));
        var beyond = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, whole[^1].Seq, null, default));
        Assert.True(beyond.IsSuccess);
        Assert.Empty(beyond.Value);

        // A page is never larger than the most the service gives, whatever is asked.
        var greedy = (await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, null, int.MaxValue, default))).Value;
        Assert.Equal(whole.Count, greedy.Count);
        var none = (await In(services => services.GetRequiredService<CaseService>().HistoryAsync(caseId, Requester, null, 0, default))).Value;
        Assert.Single(none);
    }

    [Fact]
    public async Task A_closed_case_and_its_task_are_read_without_being_tracked()
    {
        var caseId = await Finish("SO-2");
        await In(async services =>
        {
            var found = await services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default);
            Assert.Equal("Completed", found.Value.Status);
            var taskId = await services.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking().Where(task => task.CaseId == caseId).Select(task => task.Id).SingleAsync();
            var task = await services.GetRequiredService<TaskService>().GetAsync(taskId, Clerk, default);
            Assert.True(task.IsSuccess, string.Join("; ", task.Errors));
            Assert.Equal("Completed", task.Value.Status);
            Assert.Empty(services.GetRequiredService<WorkflowDbContext>().ChangeTracker.Entries<WorkflowCase>());
            Assert.Empty(services.GetRequiredService<WorkflowDbContext>().ChangeTracker.Entries<WorkTask>());
            return true;
        });
    }

    [Fact]
    public async Task The_retention_round_deletes_a_bounded_part_in_each_pass()
    {
        await Finish("SO-3");
        await Finish("SO-4");
        var open = await Start("SO-5");
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            for (var minute = 0; minute < 5; minute++)
            {
                db.AppliedRequests.Add(new AppliedRequest($"old:{minute}", _clock.GetUtcNow().UtcDateTime.AddMinutes(minute)));
            }

            await db.SaveChangesAsync();
            return true;
        });
        var rowsBefore = await In(services => services.GetRequiredService<WorkflowDbContext>().History.CountAsync());

        // Everything closed or written before now has had its time; a pass may take three rows of each kind.
        _clock.Advance(TimeSpan.FromHours(1));
        var now = _clock.GetUtcNow().UtcDateTime;
        var passes = new List<RetentionSwept>();
        do
        {
            passes.Add(await In(services => services.GetRequiredService<IWorkflowStore>().DeleteExpiredAsync(now, now, now, trees: 1, rows: 3, default)));
        }
        while (passes[^1].More && passes.Count < 100);

        Assert.False(passes[^1].More);
        Assert.All(passes, pass => Assert.InRange(pass.CaseRows, 0, 3));
        Assert.All(passes, pass => Assert.InRange(pass.TechnicalRows, 0, 3));
        Assert.Equal([3, 2], passes.Take(2).Select(pass => pass.TechnicalRows));
        Assert.Equal(2, passes.Sum(pass => pass.Cases));
        Assert.True(passes.Count(pass => pass.CaseRows == 3) >= 2, "The record of a closed case went in more than one statement.");

        // The open case and everything of it stays; of the closed ones nothing is left.
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            Assert.Equal([open], await db.Cases.Select(@case => @case.Id).ToListAsync());
            Assert.True(await db.History.AllAsync(line => line.CaseId == open));
            Assert.InRange(await db.History.CountAsync(), 1, rowsBefore - 1);
            Assert.Equal(1, await db.Tasks.CountAsync());
            Assert.Equal(0, await db.AppliedRequests.CountAsync());
            return true;
        });
    }

    /// <summary>A sign-off the clerk signed: a closed case.</summary>
    private async Task<Guid> Finish(string businessKey)
    {
        var caseId = await Start(businessKey);
        var task = Assert.Single((await In(services => services.GetRequiredService<CaseService>().GetAsync(caseId, Requester, default))).Value.Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Clerk, new ActionInput("DONE", null, null, null), default))).IsSuccess);
        return caseId;
    }

    private async Task<Guid> Start(string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.sign-off", businessKey, null, null, null, Requester, null), default));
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
