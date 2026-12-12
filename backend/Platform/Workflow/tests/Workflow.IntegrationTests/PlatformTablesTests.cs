using BB.Application.Jobs;
using BB.Application.Messaging;
using BB.Infrastructure.Jobs;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Workflow.Contracts;
using Workflow.Infrastructure;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The platform tables of docs/plans/WORKFLOW-PLAN.md §4 in the Workflow model: mapped into the WORKFLOW schema, creatable,
/// and usable through the building blocks that own them.
/// </summary>
public sealed class PlatformTablesTests : IDisposable
{
    private static readonly string[] PlatformTables = ["OUTBOX_MESSAGES", "OUTBOX_LOCK", "INBOX_MESSAGES", "IDEMPOTENCY_KEYS", "JOB_LOCK"];

    private readonly SqliteWorkflowDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public void The_model_keeps_the_platform_tables_in_the_workflow_schema()
    {
        using var scope = _database.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();

        var mapped = db.Model.GetEntityTypes().Select(e => $"{e.GetSchema()}.{e.GetTableName()}").ToList();

        Assert.Equal("WORKFLOW", WorkflowDbContext.Schema);
        Assert.All(PlatformTables, table => Assert.Contains($"WORKFLOW.{table}", mapped));
    }

    [Fact]
    public void The_platform_tables_are_created()
    {
        using var scope = _database.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();

        var created = db.Database.SqlQueryRaw<string>("SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table'").ToList();

        Assert.All(PlatformTables, table => Assert.Contains(table, created));
    }

    [Fact]
    public async Task The_retention_job_has_its_lock_row_and_runs_once_in_its_gap()
    {
        var jobLock = _database.Services.GetRequiredService<IJobLock>();
        var runs = 0;
        Task Work(CancellationToken cancellationToken)
        {
            runs++;
            return Task.CompletedTask;
        }

        var first = await jobLock.RunAsync(WorkflowJobs.Retention, TimeSpan.FromHours(1), Work, CancellationToken.None);
        var second = await jobLock.RunAsync(WorkflowJobs.Retention, TimeSpan.FromHours(1), Work, CancellationToken.None);

        Assert.Equal(JobLockOutcome.Ran, first);
        Assert.Equal(JobLockOutcome.RanRecently, second);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task Every_single_holder_job_has_a_lock_row()
    {
        using var scope = _database.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();

        var rows = await db.Set<JobLock>().Select(l => l.Name).ToListAsync();

        Assert.Equal(new[] { WorkflowJobs.Migrations, WorkflowJobs.Retention }, rows.Order());
    }

    [Fact]
    public async Task An_event_is_stored_in_the_outbox_by_the_save_of_the_change()
    {
        var caseId = Guid.NewGuid();
        using var scope = _database.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();

        outbox.Enqueue(WorkflowTopics.Cases, caseId.ToString(), new SomethingHappened(caseId));
        Assert.Empty(await db.Set<OutboxMessage>().ToListAsync());
        await db.SaveChangesAsync();

        var message = Assert.Single(await db.Set<OutboxMessage>().AsNoTracking().ToListAsync());
        Assert.Equal("workflow.cases.v1", message.Topic);
        Assert.Equal(caseId.ToString(), message.MessageKey);
        Assert.Equal(nameof(SomethingHappened), message.EventType);
        Assert.Null(message.ProcessedAtUtc);
    }

    /// <summary>Stands in for an event record: the contracts have none yet.</summary>
    private sealed record SomethingHappened(Guid CaseId);
}
