using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Jobs.History;
using BB.Messaging.Inbox;
using BB.Messaging.Outbox;
using Integration.Domain.AsyncRequests;
using Integration.Domain.Bindings;
using Integration.Domain.Calls;
using Integration.Domain.Connections;
using Integration.Domain.InboundMessages;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;
using Integration.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence;

/// <summary>EF Core DbContext of the Integration service (docs/plans/INTEGRATION-PLAN.md §10). Every table lives in the INTEGRATION schema.</summary>
public sealed class IntegrationDbContext(DbContextOptions<IntegrationDbContext> options) : DbContext(options)
{
    public const string Schema = "INTEGRATION";

    public DbSet<Connection> Connections => Set<Connection>();

    public DbSet<ConnectionSecret> Secrets => Set<ConnectionSecret>();

    public DbSet<Binding> Bindings => Set<Binding>();

    public DbSet<Partner> Partners => Set<Partner>();

    public DbSet<PartnerKey> PartnerKeys => Set<PartnerKey>();

    public DbSet<Call> Calls => Set<Call>();

    public DbSet<AsyncRequest> AsyncRequests => Set<AsyncRequest>();

    public DbSet<InboundMessage> InboundMessages => Set<InboundMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IntegrationDbContext).Assembly);

        // Building blocks, as in every service: Kafka inbox (async requests from I4), outbox (audit entries now; results
        // and inbound events later), its publisher lock, and Idempotency-Key requests (BB.Web WithIdempotency).
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxLockConfiguration());
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());

        // Background jobs of Integration.Worker (docs/plans/BACKGROUND-JOBS-PLAN.md D9-D11, docs/plans/INTEGRATION-PLAN.md I9): run
        // history (JOB_RUNS, JOB_RUN_EVENTS), paused schedules (JOB_SCHEDULES), operator submissions (JOB_SUBMISSIONS) and
        // one JOB_LOCK row per non-concurrent job. Part of the normal Integration migrations.
        modelBuilder.ApplyJobHistory();
        modelBuilder.ApplyConfiguration(new JobLockConfiguration(IntegrationJobs.LockNames));
    }
}
