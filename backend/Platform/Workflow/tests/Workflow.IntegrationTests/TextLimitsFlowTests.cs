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
/// A text that is longer than the place it is stored in never reaches the database: a caller's value refuses the
/// command with a validation problem and keeps nothing, a text the service makes itself is cut. SQLite, which these
/// tests run on, would keep such a value; Oracle would fail the save.
/// </summary>
public sealed class TextLimitsFlowTests : IAsyncLifetime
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

        var clerk = new PersonRecord("buying", Clerk, null, [("CLERKS", "*"), ("BUYERS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(clerk, default))).IsSuccess);
        foreach (var document in new[] { SampleDocuments.SignOff, SampleDocuments.VendorCheck })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_comment_too_long_for_its_column_refuses_the_action_and_keeps_nothing()
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.sign-off", "SO-1", null, null, null, Requester, null), default));
        var caseId = started.Value.Case.Id;
        var task = Assert.Single(started.Value.Case.Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        var linesBefore = await In(services => services.GetRequiredService<WorkflowDbContext>().History.CountAsync(line => line.CaseId == caseId));

        // One character more than fits: a validation problem that names the field, and the task is as it was.
        var refused = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(
            task.Id, Clerk, new ActionInput("DONE", null, new string('c', TextLimits.Text + 1), null), default));
        var problem = Assert.Single(refused.Errors);
        Assert.Equal(("Workflow.Value.TooLong", BB.Domain.ErrorType.Validation, "comment"), (problem.Code, problem.Type, problem.Field));
        Assert.Contains("2001", problem.Message, StringComparison.Ordinal);
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            Assert.Equal(WorkTaskStatus.Reserved, (await db.Tasks.SingleAsync(row => row.Id == task.Id)).Status);
            Assert.Equal(CaseStatus.Running, (await db.Cases.SingleAsync(row => row.Id == caseId)).Status);
            Assert.Equal(linesBefore, await db.History.CountAsync(line => line.CaseId == caseId));
            return true;
        });

        // The longest comment that fits is kept whole.
        var done = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(
            task.Id, Clerk, new ActionInput("DONE", null, new string('c', TextLimits.Text), null), default));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        Assert.Equal(TextLimits.Text, await In(services => services.GetRequiredService<WorkflowDbContext>().History
            .Where(line => line.CaseId == caseId && line.CommentText != null).Select(line => line.CommentText!.Length).MaxAsync()));
    }

    [Fact]
    public async Task A_title_made_from_the_data_of_a_case_is_cut_to_fit()
    {
        var vendor = new string('v', 3000);
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.vendor-check", "VC-1", null, null, $$"""{"vendor":"{{vendor}}"}""", Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));

        var title = await In(services => services.GetRequiredService<WorkflowDbContext>().Tasks
            .Where(task => task.CaseId == started.Value.Case.Id).Select(task => task.TitleEn).SingleAsync());
        Assert.Equal(TextLimits.Text, title.Length);
        Assert.StartsWith("Check vvv", title, StringComparison.Ordinal);
        Assert.EndsWith("v…", title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_too_long_for_the_directory_is_refused_and_the_person_stays_as_they_were()
    {
        var person = Guid.Parse("d1111111-1111-1111-1111-111111111111");
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(
            new PersonRecord("buying", person, "Dana", [("CLERKS", "*")], []), default))).IsSuccess);

        var refused = await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(
            new PersonRecord("buying", person, new string('n', TextLimits.Key + 1), [("BUYERS", "*")], []), default));
        var problem = Assert.Single(refused.Errors);
        Assert.Equal(("Workflow.Value.TooLong", "displayName"), (problem.Code, problem.Field));

        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            Assert.Equal("Dana", (await db.People.AsNoTracking().SingleAsync(row => row.Subject == person)).DisplayName);
            Assert.Equal(["CLERKS"], await db.Memberships.AsNoTracking().Where(row => row.Subject == person).Select(row => row.GroupCode).ToListAsync());
            return true;
        });
    }

    [Fact]
    public async Task No_save_reaches_the_database_with_a_text_that_cannot_fit()
    {
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            db.AppliedRequests.Add(new AppliedRequest(new string('k', TextLimits.Key + 1), _clock.GetUtcNow().UtcDateTime));
            var thrown = await Assert.ThrowsAsync<ValueTooLongException>(() => db.SaveChangesAsync());
            Assert.Equal(("Workflow.Value.TooLong", "requestKey"), (thrown.Error.Code, thrown.Error.Field));
            return true;
        });
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync()));
    }

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
