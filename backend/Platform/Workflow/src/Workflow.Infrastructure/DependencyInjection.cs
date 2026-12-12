using BB.Infrastructure.Health;
using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Audit.Client;
using Platform.Audit.Client.Capture;
using Workflow.Application.Configuration;
using Workflow.Application.Ports;
using Workflow.Infrastructure.Configuration;
using Workflow.Infrastructure.Messaging;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;

namespace Workflow.Infrastructure;

/// <summary>
/// Registers the Workflow infrastructure: the settings of the service, Oracle persistence (WORKFLOW schema), the outbox
/// that sends events to Kafka, the idempotency store, the job lock and the audit of data changes.
/// </summary>
public static class DependencyInjection
{
    public const string ConnectionStringName = "WorkflowDb";

    /// <param name="database">
    /// Left out, the service runs on Oracle with the connection string <see cref="ConnectionStringName"/>. Given, it
    /// names the database instead and no connection string is read: a test hosts the real service on a database it
    /// makes from the model.
    /// </param>
    public static IServiceCollection AddWorkflowInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<IServiceProvider, DbContextOptionsBuilder>? database = null)
    {
        var useDatabase = database ?? OracleDatabase(configuration);

        // The Workflow section (docs/WORKFLOW-PLAN.md §6.7): every key has a default; a wrong value stops the start.
        var settings = configuration.GetSection(WorkflowOptions.SectionName);
        services.AddOptions<WorkflowOptions>()
            .Bind(settings)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<WorkflowOptions>>(new WorkflowOptionsValidator(settings));
        // The application layer has no options package: its handlers take the settings themselves.
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<WorkflowOptions>>().Value);

        // Readiness fails while this pod cannot reach the database, and while a migration of this build is not applied
        // yet (docs/WORKFLOW-PLAN.md §6.7): a pod never serves a schema older than its code. A database made from the
        // model has no migration applied, so a host that names its own database leaves the schema check out.
        services.AddPlatformDatabaseReadiness<WorkflowDbContext>(configuration);
        if (database is null)
        {
            services.AddHealthChecks().AddCheck<SchemaReadinessCheck>(SchemaReadinessCheck.Name, tags: [PlatformHealth.ReadinessTag]);
        }

        services.AddDbContext<WorkflowDbContext>((sp, options) =>
        {
            useDatabase(sp, options);
            // Audit entries go into the outbox of the same save (before the outbox interceptor looks for new rows); a
            // commit that adds outbox rows wakes the Kafka publisher at once.
            options.AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<OutboxSaveChangesInterceptor>());
        });

        services.AddIdempotencyStore<WorkflowDbContext>(configuration);

        // Events: written to OUTBOX_MESSAGES by the use cases, sent to the workflow.*.v1 topics in the background.
        services.AddKafkaMessaging(configuration);
        services.AddKafkaOutbox<WorkflowDbContext>();

        // Who changed an audited entity and when goes to audit.entries.v1, through the same outbox.
        services.AddPlatformAudit(configuration, serviceName: "Workflow");

        // Single-holder jobs: the retention sweep runs on one pod at a time (WorkflowJobs).
        services.AddJobLock<WorkflowDbContext>();
        services.AddScoped<IWorkflowStore, EfWorkflowStore>();
        services.AddKafkaConsumer<WorkflowCommandsConsumer>();
        services.AddSingleton<WorkerRounds>();
        services.AddSingleton<IBackgroundRounds>(provider => provider.GetRequiredService<WorkerRounds>());
        services.AddHostedService<WorkflowWorker>();

        // What waits in the database, read by every pod for the measures of the service (Company.Workflow).
        services.AddSingleton<BacklogSampler>();
        services.AddHostedService(provider => provider.GetRequiredService<BacklogSampler>());

        // Time is TimeProvider everywhere (a fake clock in tests). The registrations above already add
        // TimeProvider.System when none is registered, so it is not added again here.
        return services;
    }

    private static Action<IServiceProvider, DbContextOptionsBuilder> OracleDatabase(IConfiguration configuration)
    {
        var connectionString = configuration.GetPlatformConnectionString(ConnectionStringName);
        var database = configuration.GetDatabaseOptions();

        return (_, options) => options.UseOracle(connectionString, oracle =>
        {
            oracle.MigrationsHistoryTable("__EFMigrationsHistory", WorkflowDbContext.Schema);
            oracle.CommandTimeout(database.CommandTimeoutSeconds());
            oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23);
        });
    }
}
