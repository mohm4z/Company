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
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// A text that is longer than its column never reaches the database. The engine refuses the texts a caller gives;
/// the store is the last guard for a value that came another way. SQLite, which these tests run on, would keep such
/// a value, and Oracle would fail the save.
/// </summary>
public sealed class TextLimitsFlowTests : IAsyncLifetime
{
    private const int CodeColumn = 100;
    private const int KeyColumn = 200;
    private const int TextColumn = 2000;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");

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

        var clerk = new PersonRecord("buying", Clerk, null, [("CLERKS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(clerk, default))).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_comment_as_long_as_its_column_is_kept_and_one_character_more_is_refused()
    {
        await Publish(SampleDocuments.SignOff);
        var (caseId, taskId) = await StartAndClaim("buying.sign-off", "SO-1");

        var refused = await Complete(taskId, new string('c', TextColumn + 1));
        var problem = Assert.Single(refused.Errors);
        Assert.Equal((WorkflowErrors.Action.InputsInvalid.Code, "comment"), (problem.Code, problem.Field));
        Assert.Equal(WorkTaskStatus.Reserved, await In(services => services.GetRequiredService<WorkflowDbContext>().Tasks.Where(task => task.Id == taskId).Select(task => task.Status).SingleAsync()));

        var done = await Complete(taskId, new string('c', TextColumn));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        Assert.Equal(TextColumn, await In(services => services.GetRequiredService<WorkflowDbContext>().History
            .Where(line => line.CaseId == caseId && line.CommentText != null).Select(line => line.CommentText!.Length).MaxAsync()));
    }

    /// <summary>
    /// The rules of a definition allow an outcome word of 120 characters and the column holds 100. No check of the
    /// engine sees it; the guard refuses the action, on every database, and the case stays as it was.
    /// </summary>
    [Fact]
    public async Task A_value_no_check_saw_refuses_the_command_and_keeps_nothing()
    {
        var outcome = new string('O', CodeColumn + 10);
        await Publish(SampleDocuments.SignOff.Replace("\"outcome\": \"SIGNED\"", $"\"outcome\": \"{outcome}\"", StringComparison.Ordinal));
        var (caseId, taskId) = await StartAndClaim("buying.sign-off", "SO-2");
        var linesBefore = await In(services => services.GetRequiredService<WorkflowDbContext>().History.CountAsync(line => line.CaseId == caseId));

        var refused = await Complete(taskId, null);
        var problem = Assert.Single(refused.Errors);
        Assert.Equal((WorkflowErrors.Action.InputsInvalid.Code, "outcome"), (problem.Code, problem.Field));
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            Assert.Equal(WorkTaskStatus.Reserved, (await db.Tasks.SingleAsync(task => task.Id == taskId)).Status);
            Assert.Equal(CaseStatus.Running, (await db.Cases.SingleAsync(row => row.Id == caseId)).Status);
            Assert.Equal(linesBefore, await db.History.CountAsync(line => line.CaseId == caseId));
            return true;
        });
    }

    [Fact]
    public async Task No_save_reaches_the_database_with_a_text_that_cannot_fit()
    {
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            db.AppliedRequests.Add(new AppliedRequest(new string('k', KeyColumn + 1), DateTime.UtcNow));
            var thrown = await Assert.ThrowsAsync<ValueTooLongException>(() => db.SaveChangesAsync());
            Assert.Equal(("requestKey", KeyColumn + 1, KeyColumn), (thrown.Field, thrown.Length, thrown.Limit));
            return true;
        });
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync()));

        // The longest key that fits is saved.
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            db.AppliedRequests.Add(new AppliedRequest(new string('k', KeyColumn), DateTime.UtcNow));
            return await db.SaveChangesAsync();
        });
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync()));
    }

    private async Task Publish(string document)
    {
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
        Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
    }

    private async Task<(Guid Case, Guid Task)> StartAndClaim(string definition, string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput(definition, businessKey, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var task = Assert.Single(await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Clerk, 50, default)));
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        return (started.Value.Case.Id, task.Id);
    }

    private Task<BB.Domain.Result<Application.Models.TaskDto>> Complete(Guid taskId, string? comment) =>
        In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Clerk, new ActionInput("DONE", null, comment, null), default));

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
