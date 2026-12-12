using AuthZ.Application.Abstractions;
using AuthZ.Application.Features.UserAccess.Queries;
using AuthZ.Domain.PermissionCatalog;
using AuthZ.Domain.Roles;
using AuthZ.Domain.UserAccess;
using AuthZ.Infrastructure.Messaging.Consumers;
using AuthZ.Infrastructure.Persistence;
using AuthZ.Infrastructure.Persistence.ReadModels;
using AuthZ.Infrastructure.Persistence.Repositories;
using AuthZ.Infrastructure.Time;
using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Client;
using Platform.Audit.Client.Capture;

namespace AuthZ.Infrastructure;

/// <summary>
/// Registers the Authorization infrastructure: Oracle persistence (AUTHZ schema), repositories, clock, the outbox that
/// sends snapshots to Kafka, and the consumers of permission manifests and Identity's user events.
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "AuthZDb";

    public static IServiceCollection AddAuthZInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
        var database = configuration.GetDatabaseOptions();

        // Readiness fails while this pod cannot reach Oracle (round-2 A-06).
        services.AddPlatformDatabaseReadiness<AuthZDbContext>(configuration);
        services.AddDbContext<AuthZDbContext>((sp, options) => options
            .UseOracle(connectionString, oracle =>
            {
                oracle.MigrationsHistoryTable("__EFMigrationsHistory", AuthZDbContext.Schema);
                oracle.CommandTimeout(database.CommandTimeoutSeconds());
                oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
            })
            // Audit entries of changed roles and user roles go into the outbox of the same save (before the outbox
            // interceptor looks for new rows); a commit that adds outbox rows wakes the Kafka publisher immediately.
            .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<OutboxSaveChangesInterceptor>()));

        services.AddIdempotencyStore<AuthZDbContext>(configuration);
        services.AddScoped<IPermissionCatalogRepository, PermissionCatalogRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IUserAccessRepository, UserAccessRepository>();
        services.AddScoped<IUserAccessReadStore, UserAccessReadStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();

        // Snapshots: written to OUTBOX_MESSAGES by the use cases, sent to authz.effective-permissions.v1 in the background.
        services.AddKafkaMessaging(configuration);
        services.AddKafkaOutbox<AuthZDbContext>();

        // Changes of roles (with their permissions) and of users' roles → audit.entries.v1, through the outbox
        // (docs/plans/AUDIT-PLAN.md §4, decision A9).
        services.AddPlatformAudit(configuration, serviceName: "Authorization");

        // Manifests (authz.permission-manifests.v1) → catalog; Identity's users (identity.users.v1) → USERS copy.
        services.AddKafkaConsumer<PermissionManifestsConsumer>();
        services.AddKafkaConsumer<IdentityUserEventsConsumer>();

        // Single-holder jobs (round-3 A-02): the snapshot reconciler runs on one pod at a time (AuthZJobs).
        services.AddJobLock<AuthZDbContext>();
        return services;
    }
}
