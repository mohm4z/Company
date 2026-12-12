using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Jobs.History;
using BB.Messaging.Inbox;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Sales.Domain.Customers;
using Sales.Domain.Warehouses;
using Sales.Infrastructure.Jobs;

namespace Sales.Infrastructure.Persistence;

/// <summary>EF Core DbContext of the Sales service. Every table lives in the SALES schema.</summary>
public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options) : DbContext(options)
{
    public const string Schema = "SALES";

    public DbSet<Customer> Customers => Set<Customer>();

    /// <summary>Sales' copy of Inventory's warehouses, kept up to date by a Kafka consumer.</summary>
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SalesDbContext).Assembly);

        // INBOX_MESSAGES: ids of the Kafka messages already handled, so a redelivery is skipped (BB.Messaging).
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());

        // OUTBOX_MESSAGES: audit entries waiting to be sent to Kafka (BB.Messaging, Platform.Audit.Client).
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxLockConfiguration());
        // Idempotency-Key requests (round-3 B-03, BB.Web WithIdempotency).
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());

        // Background jobs of Sales.Worker (docs/plans/BACKGROUND-JOBS-PLAN.md D9-D11): run history (JOB_RUNS, JOB_RUN_EVENTS),
        // paused schedules (JOB_SCHEDULES) and one JOB_LOCK row per non-concurrent job. Part of the normal Sales
        // migrations; Sales.Api only owns the tables, it never runs jobs.
        modelBuilder.ApplyJobHistory();
        modelBuilder.ApplyConfiguration(new JobLockConfiguration(SalesJobs.LockNames));
    }
}
