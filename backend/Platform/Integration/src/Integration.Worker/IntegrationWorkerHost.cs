using BB.Jobs.Definitions;
using BB.Jobs.Hosting;
using BB.Jobs.Management;
using BB.Observability;
using BB.Security;
using BB.Web;
using Integration.Application;
using Integration.Application.Permissions;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Infrastructure;
using Integration.Infrastructure.Async;
using Integration.Infrastructure.Jobs;
using Integration.Infrastructure.Persistence;
using Integration.Worker.Jobs;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Worker;

/// <summary>
/// How <c>Integration.Worker</c> is put together (docs/plans/INTEGRATION-PLAN.md D21, §15; docs/plans/BACKGROUND-JOBS-PLAN.md §5,
/// §6). <c>Program.cs</c> calls these, and so do the tests, so both build the same host.
/// </summary>
public static class IntegrationWorkerHost
{
    /// <summary>Name of the deployable in logs, traces and metrics (<c>service.name</c>).</summary>
    public const string ObservabilityName = "integration-worker";

    /// <summary>Title of the OpenAPI document and the Swagger UI.</summary>
    public const string ApiTitle = "Integration jobs";

    /// <summary>
    /// The worker's services: the connectors, Integration's use cases and persistence (with the outbox publisher), the
    /// consumer of <c>integration.requests.v1</c> with the retry pump (I4) and the inbound pump (I5), and, from I9, the
    /// purge jobs on <c>BB.Jobs</c> with their management API (authentication and permission enforcement without a
    /// manifest: Integration.Api declares <c>Integration.Jobs.View</c> / <c>Integration.Jobs.Manage</c>).
    /// </summary>
    public static WebApplicationBuilder AddIntegrationWorker(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlatformObservability(ObservabilityName);
        // The job management API's document (/openapi/v1.json; Swagger UI in Development). Routes are /jobs/{service}/...,
        // the same in every worker, so the frontend uses one client for all of them (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §10).
        builder.Services.AddServiceApiDocs(ApiTitle, "Integration's background jobs: definitions, runs, run now / at, pause and resume, "
            + "retry and cancel. Every route is under /jobs/{service} (here `integration`). Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");

        builder.Services.AddConnector<MockPartnerConnector>();
        builder.Services.AddIntegrationApplication(enforceAllowedHosts: !builder.Environment.IsDevelopment());
        builder.Services.AddIntegrationInfrastructure(builder.Configuration);
        builder.Services.AddIntegrationAsyncWorker(builder.Configuration);

        builder.Services.AddPlatformAuthentication(builder.Configuration);
        builder.Services.AddPlatformAuthorization(builder.Configuration);
        builder.AddPlatformJobs<IntegrationDbContext>(IntegrationJobs.Service, AddJobs);
        return builder;
    }

    /// <summary>Integration's jobs (the run-history purge, <c>integration.jobs.history-purge</c>, is added by <c>AddPlatformJobs</c>).</summary>
    public static void AddJobs(JobsBuilder jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        jobs.Add<PurgeCallsJob, PurgeCallsInput>(IntegrationJobs.PurgeCalls);
        jobs.Add<PurgeHistoryJob, PurgeHistoryInput>(IntegrationJobs.PurgeHistory);
        jobs.Add<PurgeMessagesJob, PurgeMessagesInput>(IntegrationJobs.PurgeMessages);
    }

    /// <summary>
    /// <c>--migrate</c>: the INTEGRATION schema's EF migrations (the same history Integration.Api applies, with the JOB_*
    /// tables and JOB_LOCK rows), then the Hangfire <c>HF_</c> objects. Both are idempotent.
    /// </summary>
    public static async Task MigrateAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await services.MigrateIntegrationDatabaseAsync(cancellationToken);
        await services.MigrateJobStorageAsync(cancellationToken);
    }

    /// <summary>
    /// The worker's pipeline and endpoints: health, readiness (Oracle, permissions, job storage), metrics, the OpenAPI
    /// document and the job management API (<c>/jobs/integration/...</c>; View or Manage to read, Manage to act).
    /// </summary>
    public static WebApplication UseIntegrationWorker(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UsePlatformObservability();
        app.UseGatewayForwardedHeaders();
        app.MapServiceApiDocs(ApiTitle);
        app.UsePlatformAuthentication();
        app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = ObservabilityName })).ExcludeFromDescription().AllowAnonymous();
        app.MapPlatformReadiness();
        app.MapJobManagementEndpoints(IntegrationJobs.Service, IntegrationJobPermissions.JobsView, IntegrationJobPermissions.JobsManage);
        app.VerifyEveryEndpointRequiresAPermission();
        return app;
    }
}
