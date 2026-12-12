using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Jobs.History;
using BB.Messaging.Outbox;
using Inventory.Domain.Warehouses;
using Inventory.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

/// <summary>EF Core DbContext of the Inventory service. Every table lives in the INVENTORY schema.</summary>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public const string Schema = "INVENTORY";

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(InventoryDbContext).Assembly);

        // OUTBOX_MESSAGES: integration events waiting to be sent to Kafka (BB.Messaging).
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxLockConfiguration());
        // Idempotency-Key requests (round-3 B-03, BB.Web WithIdempotency).
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());

        // Background jobs of Inventory.Worker (docs/plans/BACKGROUND-JOBS-PLAN.md D9-D11, J8): run history (JOB_RUNS,
        // JOB_RUN_EVENTS), paused schedules (JOB_SCHEDULES) and one JOB_LOCK row per non-concurrent job. Part of the normal
        // Inventory migrations; Inventory.Api only owns the tables, it never runs jobs.
        modelBuilder.ApplyJobHistory();
        modelBuilder.ApplyConfiguration(new JobLockConfiguration(InventoryJobs.LockNames));
    }
}
