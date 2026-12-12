using System.Text.Json.Serialization;
using AuthZ.Api.Endpoints.Catalog;
using AuthZ.Api.Endpoints.Overview;
using AuthZ.Api.Endpoints.Roles;
using AuthZ.Api.Endpoints.UserAccess;
using AuthZ.Api.Permissions;
using AuthZ.Api.Seeding;
using AuthZ.Api.Snapshots;
using AuthZ.Application;
using AuthZ.Application.Abstractions;
using AuthZ.Application.Features.PermissionCatalog;
using AuthZ.Application.Seeding;
using AuthZ.Infrastructure;
using AuthZ.Infrastructure.Persistence;
using BB.Observability;
using BB.Security;
using BB.Web;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;

const string ApiTitle = "Authorization";

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("authorization");

// Strict numbers: the OpenAPI document then types ints as `integer` (not `integer | string`) for the generated TS client.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddServiceApiDocs(ApiTitle,
    "Authorization service: the permission catalog (from the services' manifests), roles, and users' roles. Every change "
    + "publishes the affected users' effective permissions to Kafka, so services apply it within about a second. "
    + "Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");
builder.Services.AddAuthZApplication(
    builder.Configuration.GetSection("AuthZ:Seed").Get<AuthorizationSeed>() ?? new AuthorizationSeed(),
    builder.Configuration.GetSection("AuthZ:Catalog").Get<CatalogSettings>());
builder.Services.AddAuthZInfrastructure(builder.Configuration);
// A valid access token from Identity (BB.Security), then a permission per endpoint, checked like in every other service:
// Authorization reads its own snapshots from Kafka (it does not ask its database on each request).
builder.Services.AddPlatformAuthentication(builder.Configuration);
builder.Services.AddPlatformAuthorization(builder.Configuration, AuthorizationPermissions.Declare);
builder.Services.AddSingleton<IPublishedSnapshots, PublishedSnapshots>();
builder.Services.AddHostedService<SnapshotReconciler>();

var app = builder.Build();

// Round-2 A-09: `dotnet AuthZ.Api.dll --migrate` brings the AUTHZ schema up to date and exits. The Helm chart runs it
// once per release, as a pre-install/pre-upgrade Job, before any new pod starts; pods only migrate in Development.
// Round-3 A-02: the seed (system and seed roles) runs there too, once per release, never in several pods at once.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateAuthZDatabaseAsync();
    await app.Services.SeedAuthZAsync();
    return;
}

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    // Dev convenience: bring the AUTHZ schema up to date and seed it on start (one process). Other environments do both
    // in the --migrate Job.
    await app.Services.MigrateAuthZDatabaseAsync();
    await app.Services.SeedAuthZAsync();
}

app.MapServiceApiDocs(ApiTitle);
app.UsePlatformAuthentication();
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "authorization" })).ExcludeFromDescription().AllowAnonymous();
app.MapPlatformReadiness();
app.MapOverviewEndpoints();
app.MapCatalogEndpoints();
app.MapRoleEndpoints();
app.MapUserAccessEndpoints();
app.VerifyEveryEndpointRequiresAPermission();

app.Run();
