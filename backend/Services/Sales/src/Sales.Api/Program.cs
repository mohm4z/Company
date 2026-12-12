using System.Text.Json.Serialization;
using BB.Grpc.Server;
using BB.Observability;
using BB.Security;
using BB.Security.ServiceCallers;
using BB.Web;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;
using Platform.Notification.Client;
using Sales.Api.Permissions;
using Sales.Api.Endpoints.Customers;
using Sales.Api.Endpoints.Warehouses;
using Sales.Api.GrpcServices;
using Sales.Application;
using Sales.Infrastructure;
using Sales.Infrastructure.Persistence;
using Sales.Infrastructure.Realtime;

const string ApiTitle = "Sales";

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("sales");

// Strict numbers: the OpenAPI document then types ints as `integer` (not `integer | string`) for the generated TS client.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddServiceApiDocs(ApiTitle, "Sales service: customers, and a read-only copy of Inventory's warehouses fed by Kafka. Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");
builder.Services.AddSalesApplication();
builder.Services.AddSalesInfrastructure(builder.Configuration);
// Every endpoint needs a valid access token from the Identity service (BB.Security); health and OpenAPI opt out.
builder.Services.AddPlatformAuthentication(builder.Configuration);
// Every endpoint also needs a permission: declared here (manifest to Authorization), checked from the Kafka snapshot cache.
builder.Services.AddPlatformAuthorization(builder.Configuration, SalesPermissionManifest.Declare);
// Thin "changed" messages through the outbox to Notification; topics and their permissions published at startup.
builder.Services.AddPlatformRealtime(builder.Configuration, SalesRealtimeTopics.Service, SalesRealtimeTopics.Declare);
// Internal gRPC API for other services (docs/plans/INTEGRATION-PLAN.md §5): its own HTTP/2 port (Grpc:Port, 8081 in
// containers), service tokens only (audience "sales").
builder.AddPlatformGrpcServer();
builder.Services.TryAddSingleton(TimeProvider.System);

var app = builder.Build();

// Round-2 A-09: `dotnet Sales.Api.dll --migrate` brings the SALES schema up to date and exits. The Helm chart runs it
// once per release, as a pre-install/pre-upgrade Job, before any new pod starts; pods only migrate in Development.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateSalesDatabaseAsync();
    return;
}

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    // Dev convenience: bring the SALES schema up to date on start. Other environments run migrations in the pipeline.
    await app.Services.MigrateSalesDatabaseAsync();
}

app.MapServiceApiDocs(ApiTitle);
app.UsePlatformAuthentication();
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "sales" })).ExcludeFromDescription().AllowAnonymous();
app.MapPlatformReadiness();
app.MapCustomerEndpoints();
app.MapWarehouseEndpoints();
app.MapPlatformGrpcService<SalesInternalGrpcService>().RequireServiceCaller(SalesInternalGrpcService.Scope);
app.VerifyEveryEndpointRequiresAPermission();

app.Run();
