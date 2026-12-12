using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Messaging.Inbox;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Directory;

namespace Workflow.Infrastructure.Persistence;

/// <summary>
/// EF Core DbContext of the Workflow service. Every table lives in the WORKFLOW schema, which only this service reads or
/// writes (docs/WORKFLOW-PLAN.md §4). For now it holds the platform tables alone, unchanged from the building blocks;
/// the engine's own tables come with their configurations in this assembly, and the first migration is created then.
/// </summary>
public sealed class WorkflowDbContext(DbContextOptions<WorkflowDbContext> options) : DbContext(options)
{
    public const string Schema = "WORKFLOW";

    public DbSet<Definition> Definitions => Set<Definition>();

    public DbSet<Setting> Settings => Set<Setting>();

    public DbSet<CalendarRecord> Calendars => Set<CalendarRecord>();

    public DbSet<MigrationPlan> MigrationPlans => Set<MigrationPlan>();

    public DbSet<MigrationRefusal> MigrationRefusals => Set<MigrationRefusal>();

    public DbSet<WorkflowCase> Cases => Set<WorkflowCase>();

    public DbSet<WorkTask> Tasks => Set<WorkTask>();

    public DbSet<WorkJob> Jobs => Set<WorkJob>();

    public DbSet<HistoryEntry> History => Set<HistoryEntry>();

    public DbSet<WorkTimer> Timers => Set<WorkTimer>();

    public DbSet<Incident> Incidents => Set<Incident>();

    public DbSet<KeptMessage> KeptMessages => Set<KeptMessage>();

    public DbSet<AppliedRequest> AppliedRequests => Set<AppliedRequest>();

    public DbSet<Person> People => Set<Person>();

    public DbSet<GroupMembership> Memberships => Set<GroupMembership>();

    public DbSet<ManagerRelation> Managers => Set<ManagerRelation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WorkflowDbContext).Assembly);

        // OUTBOX_MESSAGES and OUTBOX_LOCK: events, audit entries and realtime changes leave in the transaction of the change.
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxLockConfiguration());

        // IDEMPOTENCY_KEYS: the first answer of a POST with an Idempotency-Key, replayed for a repeat.
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());

        // INBOX_MESSAGES: commands already applied, so a redelivered one does nothing.
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());

        // The retention round deletes the commands handled longest ago first.
        modelBuilder.Entity<InboxMessage>().HasIndex(message => message.HandledAtUtc).HasDatabaseName("IX_INBOX_MESSAGES_HANDLED");

        // JOB_LOCK: one row for each job that must run on one pod at a time (WorkflowJobs).
        modelBuilder.ApplyConfiguration(new JobLockConfiguration(WorkflowJobs.Retention, WorkflowJobs.Migrations));
    }
}
