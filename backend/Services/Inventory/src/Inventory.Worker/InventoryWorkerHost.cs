using BB.Jobs.Definitions;
using BB.Jobs.Hosting;
using BB.Jobs.Management;
using BB.Observability;
using BB.Security;
using BB.Web;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;
using Platform.Notification.Client;
using Inventory.Application;
using Inventory.Application.Permissions;
using Inventory.Infrastructure;
using Inventory.Infrastructure.Jobs;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Realtime;
using Inventory.Worker.Jobs;

namespace Inventory.Worker;

/// <summary>
/// How <c>Inventory.Worker</c> is put together (docs/plans/BACKGROUND-JOBS-PLAN.md §5, §6). <c>Program.cs</c> calls these, and
/// so do the tests, so both build the same host.
/// </summary>
public static class InventoryWorkerHost
{
    /// <summary>Name of the deployable in logs, traces and metrics (<c>service.name</c>).</summary>
    public const string ObservabilityName = "inventory-worker";

    /// <summary>Title of the OpenAPI document and the Swagger UI.</summary>
    public const string ApiTitle = "Inventory jobs";

    /// <summary>
    /// The worker's services: Inventory's use cases and persistence (with the outbox publisher, without the Kafka consumers,
    /// D12), authentication and permission enforcement without a manifest (D13), the realtime notifier without the topic
    /// manifest, and the jobs on the INVENTORY schema.
    /// </summary>
    public static WebApplicationBuilder AddInventoryWorker(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlatformObservability(ObservabilityName);
        // The job management API's document (/openapi/v1.json; Swagger UI in Development). Routes are /jobs/{service}/...,
        // the same in every worker, so the frontend generates one client from it (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §10).
        builder.Services.AddServiceApiDocs(ApiTitle, "Inventory's background jobs: definitions, runs, run now / at, pause and resume, "
            + "retry and cancel. Every route is under /jobs/{service} (here `inventory`). Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");
        builder.Services.AddInventoryApplication();
        builder.Services.AddInventoryPersistence(builder.Configuration);
        // Every endpoint needs a valid access token and a permission (the job management API, J5); no manifest here:
        // Inventory.Api declares Inventory.Jobs.View / Inventory.Jobs.Manage.
        builder.Services.AddPlatformAuthentication(builder.Configuration);
        builder.Services.AddPlatformAuthorization(builder.Configuration);
        // Use cases may write realtime changes through the outbox; Inventory.Api publishes the topics.
        builder.Services.AddPlatformRealtimeNotifier(builder.Configuration, InventoryRealtimeTopics.Service, InventoryRealtimeTopics.Declare);
        builder.AddPlatformJobs<InventoryDbContext>(InventoryJobs.Service, AddJobs);
        return builder;
    }

    /// <summary>Inventory's jobs (the history purge, <c>inventory.jobs.history-purge</c>, is added by <c>AddPlatformJobs</c>).</summary>
    public static void AddJobs(JobsBuilder jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        jobs.Add<PurgeMessagesJob, PurgeMessagesInput>(InventoryJobs.PurgeMessages);
    }

    /// <summary>
    /// <c>--migrate</c>: the INVENTORY schema's EF migrations (JOB_RUNS, JOB_RUN_EVENTS, JOB_SCHEDULES, JOB_LOCK rows and
    /// everything else of Inventory), then the Hangfire <c>HF_</c> objects. Both are idempotent.
    /// </summary>
    public static async Task MigrateAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await services.MigrateInventoryDatabaseAsync(cancellationToken);
        await services.MigrateJobStorageAsync(cancellationToken);
    }

    /// <summary>
    /// The worker's pipeline and endpoints: health, readiness (Oracle, permissions, job storage), metrics, the OpenAPI
    /// document and the job management API (<c>/jobs/inventory/...</c>; View or Manage to read, Manage to act).
    /// </summary>
    public static WebApplication UseInventoryWorker(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UsePlatformObservability();
        app.UseGatewayForwardedHeaders();
        app.MapServiceApiDocs(ApiTitle);
        app.UsePlatformAuthentication();
        app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = ObservabilityName })).ExcludeFromDescription().AllowAnonymous();
        app.MapPlatformReadiness();
        app.MapJobManagementEndpoints(InventoryJobs.Service, InventoryPermissions.JobsView, InventoryPermissions.JobsManage);
        app.VerifyEveryEndpointRequiresAPermission();
        return app;
    }
}
