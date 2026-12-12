using System.Text.Json.Serialization;
using BB.Security;
using BB.Web;
using Microsoft.EntityFrameworkCore;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;
using Platform.Notification.Client;
using Workflow.Api.Endpoints;
using Workflow.Api.Permissions;
using Workflow.Application;
using Workflow.Application.Ports;
using Workflow.Infrastructure;

namespace Workflow.Api;

/// <summary>
/// The Workflow service as a host: what it registers and what it maps. Program.cs calls the two methods between the
/// observability calls and the migration role it keeps; a test calls the same two to run the real service.
/// </summary>
public static class WorkflowHost
{
    private const string ApiTitle = "Workflow";

    /// <param name="database">
    /// Left out, the service runs on Oracle. Given, it names the database of the <c>WorkflowDbContext</c> instead, so
    /// that a test hosts the real service on another database.
    /// </param>
    public static WebApplicationBuilder AddWorkflowService(
        this WebApplicationBuilder builder,
        Action<IServiceProvider, DbContextOptionsBuilder>? database = null)
    {
        // Strict numbers: the OpenAPI document then types ints as `integer` (not `integer | string`) for the generated TS client.
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
        builder.Services.AddServiceApiDocs(ApiTitle, "Workflow service: definitions, cases, tasks and jobs. Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");
        builder.Services.AddWorkflowApplication();
        builder.Services.AddWorkflowInfrastructure(builder.Configuration, database);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICallerPermissions, CallerPermissions>();
        // Every endpoint needs a valid access token from the Identity service (BB.Security); health and OpenAPI opt out.
        builder.Services.AddPlatformAuthentication(builder.Configuration);
        // Every endpoint also needs a permission: declared here (manifest to Authorization), checked from the Kafka snapshot cache.
        builder.Services.AddPlatformAuthorization(builder.Configuration, WorkflowPermissions.Declare);
        // Thin "changed" messages through the outbox to Notification; topics and their permissions published at startup.
        builder.Services.AddPlatformRealtime(builder.Configuration, WorkflowRealtimeTopics.Service, WorkflowRealtimeTopics.Declare);

        return builder;
    }

    public static WebApplication MapWorkflowService(this WebApplication app)
    {
        app.UseGatewayForwardedHeaders();
        app.MapServiceApiDocs(ApiTitle);
        app.UsePlatformAuthentication();
        app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "workflow" })).ExcludeFromDescription().AllowAnonymous();
        app.MapPlatformReadiness();
        app.MapWorkflowEndpoints();
        app.VerifyEveryEndpointRequiresAPermission();

        return app;
    }
}
