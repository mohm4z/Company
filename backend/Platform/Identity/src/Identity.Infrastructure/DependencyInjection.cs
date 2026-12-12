using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Outbox;
using Identity.Application.Abstractions;
using Identity.Application.Features.Users.Queries;
using Identity.Domain.Users;
using Identity.Infrastructure.Clients;
using Identity.Infrastructure.Passwords;
using Identity.Infrastructure.Persistence;
using Identity.Infrastructure.Persistence.ReadModels;
using Identity.Infrastructure.Persistence.Repositories;
using Identity.Infrastructure.Sessions;
using Identity.Infrastructure.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit.Client;
using Platform.Audit.Client.Capture;

namespace Identity.Infrastructure;

/// <summary>
/// Registers the Identity infrastructure: Oracle persistence, repositories, password hashing, the OpenIddict core
/// (stores on the same DbContext), sessions, clock and the Kafka outbox. The OpenIddict server itself is set up by the Api.
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "IdentityDb";

    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
        var database = configuration.GetDatabaseOptions();

        // Readiness fails while this pod cannot reach Oracle (round-2 A-06).
        services.AddPlatformDatabaseReadiness<IdentityDbContext>(configuration);
        services.AddDbContext<IdentityDbContext>((sp, options) => options
            .UseOracle(connectionString, oracle =>
            {
                oracle.MigrationsHistoryTable("__EFMigrationsHistory", IdentityDbContext.Schema);
                oracle.CommandTimeout(database.CommandTimeoutSeconds());
                oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
            })
            // Audit entries of changed users go into the outbox of the same save (before the outbox interceptor looks for
            // new rows); a commit that adds outbox rows wakes the Kafka publisher immediately.
            .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<OutboxSaveChangesInterceptor>()));

        services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore().UseDbContext<IdentityDbContext>();
                // A machine client may hold two secrets at once, for rotation (docs/plans/INTEGRATION-PLAN.md §5.1).
                options.ReplaceApplicationManager(typeof(RotatingSecretApplicationManager<>));
            });

        services.AddIdempotencyStore<IdentityDbContext>(configuration);
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserReadStore, UserReadStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<ISessionStore, OpenIddictSessionStore>();
        services.AddSingleton<IPasswordHasher, AspNetPasswordHasher>();
        services.AddSingleton<IClock, SystemClock>();

        // User and security events: written to OUTBOX_MESSAGES by the handlers, sent to Kafka by a background publisher.
        services.AddKafkaMessaging(configuration);
        services.AddKafkaOutbox<IdentityDbContext>();

        // Changes of users (profile, status, external logins) → audit.entries.v1, through the outbox (docs/plans/AUDIT-PLAN.md §5).
        services.AddPlatformAudit(configuration, serviceName: "Identity");
        return services;
    }
}
