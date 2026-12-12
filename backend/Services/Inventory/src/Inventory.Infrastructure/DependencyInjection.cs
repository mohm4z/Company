using BB.Caching;
using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Outbox;
using Inventory.Application.Abstractions;
using Inventory.Application.Features.Warehouses.Queries;
using Inventory.Domain.Warehouses;
using Inventory.Infrastructure.Caching;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Persistence.ReadModels;
using Inventory.Infrastructure.Persistence.Repositories;
using Inventory.Infrastructure.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit.Client;
using Platform.Audit.Client.Capture;

namespace Inventory.Infrastructure;

/// <summary>
/// Registers the Inventory infrastructure for its two hosts (docs/plans/BACKGROUND-JOBS-PLAN.md §6, J8):
/// <list type="bullet">
/// <item><see cref="AddInventoryPersistence"/>: what both <c>Inventory.Api</c> and <c>Inventory.Worker</c> need (Oracle
/// persistence, repositories, cached reads, clock, idempotency store, the outbox with its Kafka publisher, audit capture,
/// the messaging purge);</item>
/// <item><see cref="AddInventoryInfrastructure"/>: what <c>Inventory.Api</c> calls. Inventory consumes no Kafka topic, so
/// today it is <see cref="AddInventoryPersistence"/> alone; an API-only part (consumers, D12) goes here when one comes.</item>
/// </list>
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "InventoryDb";

    /// <summary>Everything of <c>Inventory.Api</c>: <see cref="AddInventoryPersistence"/> (no Kafka consumer exists yet).</summary>
    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services, IConfiguration configuration) =>
        services.AddInventoryPersistence(configuration);

    /// <summary>
    /// What every Inventory host needs: InventoryDbContext (Oracle, audit and outbox interceptors, readiness), the
    /// repository, read stores with their cache, unit of work, clock, idempotency store, the transactional outbox and its
    /// Kafka publisher (warehouse events, audit entries and realtime changes leave through it, from the API and from jobs
    /// alike), audit capture and the messaging purge. No Kafka consumer (D12).
    /// </summary>
    public static IServiceCollection AddInventoryPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
        var database = configuration.GetDatabaseOptions();

        // Readiness fails while this pod cannot reach Oracle (round-2 A-06).
        services.AddPlatformDatabaseReadiness<InventoryDbContext>(configuration);
        services.AddDbContext<InventoryDbContext>((sp, options) => options
            .UseOracle(connectionString, oracle =>
            {
                oracle.MigrationsHistoryTable("__EFMigrationsHistory", InventoryDbContext.Schema);
                oracle.CommandTimeout(database.CommandTimeoutSeconds());
                oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
            })
            // Audit entries of changed warehouses go into the outbox of the same save (before the outbox interceptor looks
            // for new rows); a commit that adds outbox rows wakes the Kafka publisher immediately.
            .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<OutboxSaveChangesInterceptor>()));

        services.AddIdempotencyStore<InventoryDbContext>(configuration);
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        // Reads go through the cache (L1 memory, L2 Redis, backplane); Oracle is the keyed "source" behind it.
        services.AddKeyedScoped<IWarehouseReadStore, WarehouseReadStore>(CachedWarehouseReadStore.SourceKey);
        services.AddScoped<IWarehouseReadStore, CachedWarehouseReadStore>();
        services.AddPlatformCaching(configuration, serviceName: "inventory");
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<IClock, SystemClock>();

        // Warehouse events: written to OUTBOX_MESSAGES by the handlers, sent to Kafka by a background publisher.
        services.AddKafkaMessaging(configuration);
        services.AddKafkaOutbox<InventoryDbContext>();

        // Changes of warehouses → audit.entries.v1, through the outbox (docs/plans/AUDIT-PLAN.md §5).
        services.AddPlatformAudit(configuration, serviceName: "Inventory");

        // Published outbox rows, deleted by inventory.messaging.purge (docs/plans/BACKGROUND-JOBS-PLAN.md D17, J8).
        services.AddMessagePurge<InventoryDbContext>();
        return services;
    }
}
