using System.Text.Json.Serialization;
using BB.Observability;
using BB.Security;
using BB.Web;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;
using Platform.Notification.Client;
using Inventory.Api.Permissions;
using Inventory.Infrastructure.Realtime;
using Inventory.Api.Endpoints.Warehouses;
using Inventory.Application;
using Inventory.Infrastructure;
using Inventory.Infrastructure.Persistence;

const string ApiTitle = "Inventory";

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("inventory");

// Strict numbers: the OpenAPI document then types ints as `integer` (not `integer | string`) for the generated TS client.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddServiceApiDocs(ApiTitle, "Inventory service: warehouses. Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");
builder.Services.AddInventoryApplication();
builder.Services.AddInventoryInfrastructure(builder.Configuration);
// Every endpoint needs a valid access token from the Identity service (BB.Security); health and OpenAPI opt out.
builder.Services.AddPlatformAuthentication(builder.Configuration);
// Every endpoint also needs a permission: declared here (manifest to Authorization), checked from the Kafka snapshot cache.
builder.Services.AddPlatformAuthorization(builder.Configuration, InventoryPermissionManifest.Declare);
// Thin "changed" messages through the outbox to Notification; topics and their permissions published at startup.
builder.Services.AddPlatformRealtime(builder.Configuration, InventoryRealtimeTopics.Service, InventoryRealtimeTopics.Declare);

var app = builder.Build();

// Round-2 A-09: `dotnet Inventory.Api.dll --migrate` brings the INVENTORY schema up to date and exits. The Helm chart runs it
// once per release, as a pre-install/pre-upgrade Job, before any new pod starts; pods only migrate in Development.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateInventoryDatabaseAsync();
    return;
}

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    // Dev convenience: bring the INVENTORY schema up to date on start. Other environments run migrations in the pipeline.
    await app.Services.MigrateInventoryDatabaseAsync();
}

app.MapServiceApiDocs(ApiTitle);
app.UsePlatformAuthentication();
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "inventory" })).ExcludeFromDescription().AllowAnonymous();
app.MapPlatformReadiness();
app.MapWarehouseEndpoints();
app.VerifyEveryEndpointRequiresAPermission();

app.Run();
