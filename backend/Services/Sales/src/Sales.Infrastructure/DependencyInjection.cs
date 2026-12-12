using BB.Caching;
using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Outbox;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Client;
using Platform.Audit.Client.Capture;
using Sales.Application.Abstractions;
using Platform.Integration.Client;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Queries;
using Sales.Application.Features.Warehouses.Queries;
using Sales.Domain.Customers;
using Sales.Domain.Warehouses;
using Sales.Infrastructure.AntiCorruptionLayer.Integration;
using Sales.Infrastructure.Caching;
using Sales.Infrastructure.Messaging.Consumers;
using Sales.Infrastructure.Persistence;
using Sales.Infrastructure.Persistence.ReadModels;
using Sales.Infrastructure.Persistence.Repositories;
using Sales.Infrastructure.Time;

namespace Sales.Infrastructure;

/// <summary>
/// Registers the Sales infrastructure for its two hosts (docs/plans/BACKGROUND-JOBS-PLAN.md §6):
/// <list type="bullet">
/// <item><see cref="AddSalesPersistence"/>: what both <c>Sales.Api</c> and <c>Sales.Worker</c> need (Oracle persistence,
/// repositories, cached reads, clock, idempotency store, the outbox with its Kafka publisher, audit capture, the
/// messaging purge);</item>
/// <item><see cref="AddSalesIntegration"/>: the API only (the Integration client: tax-number verification, the CRM
/// sync and the two Integration consumers, docs/plans/INTEGRATION-PLAN.md §16);</item>
/// <item><see cref="AddSalesKafkaConsumers"/>: the API only (the Kafka consumers, D12);</item>
/// <item><see cref="AddSalesInfrastructure"/>: all three, what <c>Sales.Api</c> calls.</item>
/// </list>
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "SalesDb";

    /// <summary>
    /// Everything of <c>Sales.Api</c>: <see cref="AddSalesPersistence"/>, <see cref="AddSalesIntegration"/> and
    /// <see cref="AddSalesKafkaConsumers"/>.
    /// </summary>
    public static IServiceCollection AddSalesInfrastructure(this IServiceCollection services, IConfiguration configuration) => services
        .AddSalesPersistence(configuration)
        .AddSalesIntegration(configuration)
        .AddSalesKafkaConsumers();

    /// <summary>
    /// What every Sales host needs: SalesDbContext (Oracle, audit and outbox interceptors, readiness), repositories, read
    /// stores with their cache, unit of work, clock, idempotency store, the transactional outbox and its Kafka publisher
    /// (audit entries and realtime changes leave through it, from the API and from jobs alike), audit capture and the
    /// messaging purge. No Kafka consumer: those are <see cref="AddSalesKafkaConsumers"/>.
    /// </summary>
    public static IServiceCollection AddSalesPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
        var database = configuration.GetDatabaseOptions();

        // Readiness fails while this pod cannot reach Oracle (round-2 A-06).
        services.AddPlatformDatabaseReadiness<SalesDbContext>(configuration);
        services.AddDbContext<SalesDbContext>((sp, options) => options
            .UseOracle(connectionString, oracle =>
            {
                oracle.MigrationsHistoryTable("__EFMigrationsHistory", SalesDbContext.Schema);
                oracle.CommandTimeout(database.CommandTimeoutSeconds());
                oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
            })
            // Audit entries of changed customers go into the outbox of the same save (before the outbox interceptor looks
            // for new rows); a commit that adds outbox rows wakes the Kafka publisher immediately.
            .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<OutboxSaveChangesInterceptor>()));

        services.AddIdempotencyStore<SalesDbContext>(configuration);
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        // A customer by id goes through the cache (round-3 item 4); lists go to Oracle, on indexes.
        services.AddKeyedScoped<ICustomerReadStore, CustomerReadStore>(CachedCustomerReadStore.SourceKey);
        services.AddScoped<ICustomerReadStore, CachedCustomerReadStore>();
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        // The warehouse list goes through the cache (L1 memory, L2 Redis, backplane); Oracle is the keyed "source" behind it.
        services.AddKeyedScoped<IWarehouseReadStore, WarehouseReadStore>(CachedWarehouseReadStore.SourceKey);
        services.AddScoped<IWarehouseReadStore, CachedWarehouseReadStore>();
        services.AddPlatformCaching(configuration, serviceName: "sales");
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<IClock, SystemClock>();

        // The Kafka producer behind the outbox publisher (no consumer here).
        services.AddKafkaMessaging(configuration);

        // The customer use cases' Integration ports: off here (Sales.Worker runs no customer use case and has no
        // Integration client, service token or consumer); AddSalesIntegration puts the real ones in their place.
        services.AddSingleton(configuration.GetSection(CustomerOptions.SectionName).Get<CustomerOptions>() ?? new CustomerOptions());
        services.TryAddSingleton<ITaxNumberVerifier, NoTaxNumberVerifier>();
        services.TryAddSingleton<ICrmCustomerSync, NoCrmCustomerSync>();

        // Changes of customers → audit.entries.v1, through Sales' own outbox (docs/plans/AUDIT-PLAN.md §5).
        services.AddKafkaOutbox<SalesDbContext>();
        services.AddPlatformAudit(configuration, serviceName: "Sales");

        // Published outbox rows and old inbox rows, deleted by sales.messaging.purge (docs/plans/BACKGROUND-JOBS-PLAN.md D17).
        services.AddMessagePurge<SalesDbContext>();
        return services;
    }

    /// <summary>
    /// The Kafka consumers of Sales, <c>Sales.Api</c> only (docs/plans/BACKGROUND-JOBS-PLAN.md D12): Inventory's warehouse
    /// events (topic inventory.warehouses.v1) → SALES.WAREHOUSES. Needs <see cref="AddSalesPersistence"/>.
    /// </summary>
    public static IServiceCollection AddSalesKafkaConsumers(this IServiceCollection services)
    {
        services.AddKafkaConsumer<InventoryWarehouseEventsConsumer>();
        return services;
    }

    /// <summary>
    /// <c>Sales.Api</c> only. Tax numbers are checked with the registry through Integration (docs/plans/INTEGRATION-PLAN.md
    /// §16 flow 1) unless <c>Sales:Customers:TaxNumberVerification = Off</c>; only then is no Integration client (address,
    /// service token) needed. Verified customers also go to the partner CRM (flow 2) unless
    /// <c>Sales:Customers:CrmSync = Off</c>; revoked tax numbers come back from the registry partner (flow 3). Needs
    /// <see cref="AddSalesPersistence"/> first.
    /// </summary>
    public static IServiceCollection AddSalesIntegration(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(CustomerOptions.SectionName).Get<CustomerOptions>() ?? new CustomerOptions();
        if (options.TaxNumberVerification == TaxNumberVerification.Off)
        {
            return services;
        }

        services.AddSingleton(configuration.GetSection($"{CustomerOptions.SectionName}:TaxRegistry").Get<TaxNumberRegistryOptions>() ?? new TaxNumberRegistryOptions());
        services.AddPlatformIntegrationClient(configuration);
        services.Replace(ServiceDescriptor.Scoped<ITaxNumberVerifier, IntegrationTaxNumberVerifier>());

        // Flow 3: a registry partner revokes a tax number → integration.inbound.party-verification.v1 (inbox of SALES).
        services.AddIntegrationInboundHandler<PartyVerificationRevoked, PartyVerificationRevokedHandler, SalesDbContext>(IntegrationCapabilities.PartyVerification);

        // Flow 2: verified customers go to the partner CRM (async, through the outbox); the CRM ids come back on
        // integration.results.sales.v1 (inbox of SALES, consumer group Kafka:ConsumerGroupId).
        if (options.CrmSync == CrmSync.Off)
        {
            return services;
        }

        services.Replace(ServiceDescriptor.Scoped<ICrmCustomerSync, IntegrationCrmCustomerSync>());
        services.AddIntegrationResults<SalesDbContext>();
        services.AddIntegrationResultHandler<CrmCustomerResultHandler>(IntegrationOperations.CrmUpsertCustomer);
        return services;
    }
}
