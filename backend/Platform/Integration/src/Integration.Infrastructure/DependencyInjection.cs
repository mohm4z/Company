using BB.Caching;
using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Outbox;
using Integration.Application.Abstractions;
using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.Overview;
using Integration.Application.Features.AsyncRequests.Queries;
using Integration.Application.Features.Bindings.Queries;
using Integration.Application.Features.Calls.Queries;
using Integration.Application.Features.Configuration;
using Integration.Application.Features.Connections.Queries;
using Integration.Application.Features.Inbound;
using Integration.Application.Features.Invoke;
using Integration.Application.Features.Partners;
using Integration.Connectors.Abstractions.Registration;
using Integration.Domain.AsyncRequests;
using Integration.Domain.Bindings;
using Integration.Domain.Calls;
using Integration.Domain.Connections;
using Integration.Domain.InboundMessages;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;
using Integration.Infrastructure.Caching;
using Integration.Infrastructure.Connectors;
using Integration.Infrastructure.Invocation;
using Integration.Infrastructure.Persistence;
using Integration.Infrastructure.Persistence.ReadModels;
using Integration.Infrastructure.Persistence.Repositories;
using Integration.Infrastructure.Secrets;
using Integration.Infrastructure.Seeding;
using Integration.Infrastructure.Startup;
using Integration.Infrastructure.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Audit.Client;
using Platform.Audit.Client.Capture;

namespace Integration.Infrastructure;

/// <summary>
/// The Integration infrastructure every host uses (Api, Worker, Gateway): Oracle (schema INTEGRATION) with the audit and
/// outbox interceptors, the secret protector, the connector registry and the connectors' HTTP clients, the config and
/// secret caches (BB.Caching), Kafka for the outbox, and the start-up check. Register the connectors
/// (<c>services.AddConnector&lt;T&gt;()</c>) before calling it.
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "IntegrationDb";

    public static IServiceCollection AddIntegrationInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
        var database = configuration.GetDatabaseOptions();

        // Readiness fails while this pod cannot reach Oracle.
        // Partner queries reach Sales only from the Gateway (AddIntegrationGateway replaces this one).
        services.TryAddScoped<global::Integration.Connectors.Abstractions.Internal.ICustomerDirectory, Inbound.Queries.NoCustomerDirectory>();

        services.AddPlatformDatabaseReadiness<IntegrationDbContext>(configuration);
        services.AddDbContext<IntegrationDbContext>((sp, options) => options
            .UseOracle(connectionString, oracle =>
            {
                oracle.MigrationsHistoryTable("__EFMigrationsHistory", IntegrationDbContext.Schema);
                oracle.CommandTimeout(database.CommandTimeoutSeconds());
                oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
            })
            // Audit entries of changed connections, secrets (without values), bindings and partners go into the outbox
            // of the same save; the outbox interceptor then wakes the Kafka publisher.
            .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<OutboxSaveChangesInterceptor>()));

        services.AddIdempotencyStore<IntegrationDbContext>(configuration);
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IConnectionRepository, ConnectionRepository>();
        services.AddScoped<ISecretRepository, SecretRepository>();
        services.AddScoped<IBindingRepository, BindingRepository>();
        services.AddScoped<IPartnerKeyRepository, PartnerKeyRepository>();
        services.AddScoped<IPartnerRepository, PartnerRepository>();
        services.AddScoped<IPartnerReadStore, PartnerReadStore>();
        services.AddScoped<IInboundMessageRepository, InboundMessageRepository>();
        services.AddScoped<IInboundMessageReadStore, InboundMessageReadStore>();
        services.AddScoped<ICallRepository, CallRepository>();
        services.AddScoped<IConnectionReadStore, ConnectionReadStore>();
        services.AddScoped<IBindingReadStore, BindingReadStore>();
        services.AddScoped<ICallReadStore, CallReadStore>();
        services.AddScoped<IAsyncRequestRepository, AsyncRequestRepository>();
        services.AddScoped<IAsyncRequestReadStore, AsyncRequestReadStore>();
        services.AddScoped<IOverviewReadStore, OverviewReadStore>();
        services.AddSingleton(configuration.GetSection(IntegrationAsyncOptions.SectionName).Get<IntegrationAsyncOptions>() ?? new IntegrationAsyncOptions());
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();

        AddSecrets(services, configuration);
        AddConnectors(services);
        AddSyncInvocation(services, configuration);

        // Runtime configuration: L1 per pod + Redis, invalidated through the backplane (docs/plans/INTEGRATION-PLAN.md §10).
        services.AddPlatformCaching(configuration, serviceName: "integration");
        services.AddSingleton<IConnectionConfigStore, CachedConnectionConfigStore>();
        services.AddSingleton<ISecretStore, CachedSecretStore>();

        // Audit entries, async results (I4) and, from I5, inbound events leave through Integration's own outbox.
        services.AddKafkaMessaging(configuration);
        services.AddKafkaOutbox<IntegrationDbContext>();
        services.AddPlatformAudit(configuration, serviceName: "Integration");

        // Retention (docs/plans/INTEGRATION-PLAN.md §10, I9): the calls log, finished async requests and handled inbound
        // messages, and the published outbox / handled inbox rows; deleted by Integration.Worker's purge jobs.
        services.AddScoped<IIntegrationRetention, Persistence.Retention.EfIntegrationRetention>();
        services.AddMessagePurge<IntegrationDbContext>();

        services.AddHostedService<IntegrationStartupCheck>();
        return services;
    }

    /// <summary>Integration.Api only: applies <c>Integration:Seed</c> at start (after the start-up check).</summary>
    public static IServiceCollection AddIntegrationSeeding(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));
        services.AddHostedService<IntegrationSeeder>();
        return services;
    }

    /// <summary>The sync invoke pipeline (docs/plans/INTEGRATION-PLAN.md §7) with this pod's resilience state and metrics.</summary>
    private static void AddSyncInvocation(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<IntegrationCallerOptions>(options => configuration.GetSection(IntegrationCallerOptions.SectionName).Bind(options.Callers));
        services.AddSingleton<SyncResilience>();
        services.AddSingleton<IntegrationMetrics>();
        services.AddSingleton<ICallLog, EfCallLog>();
        services.AddScoped<ISyncInvoker, SyncInvoker>();
    }

    private static void AddSecrets(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SecretKeyOptions>().Bind(configuration.GetSection(SecretKeyOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SecretKeyOptions>, SecretKeyOptionsValidator>());
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
    }

    private static void AddConnectors(IServiceCollection services)
    {
        services.AddSingleton<ConnectorRegistry>();
        services.AddSingleton<IConnectorCatalog>(sp => sp.GetRequiredService<ConnectorRegistry>());
        services.AddScoped<IConnectionTestRunner, ConnectionTestRunner>();

        // One named HTTP client per connector registered so far (AddConnector<T>() comes first).
        var registered = services
            .Where(d => d.ServiceType == typeof(RegisteredConnector) && d.ImplementationInstance is RegisteredConnector)
            .Select(d => (RegisteredConnector)d.ImplementationInstance!)
            .ToList();
        services.AddConnectorHttpClients(new ConnectorRegistry(registered));
    }
}
