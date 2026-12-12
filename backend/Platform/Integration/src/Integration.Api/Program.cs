using System.Text.Json.Serialization;
using BB.Grpc.Server;
using BB.Observability;
using BB.Security;
using BB.Web;
using BB.Security.ServiceCallers;
using Integration.Api.Endpoints.AsyncRequests;
using Integration.Api.Endpoints.Bindings;
using Integration.Api.Endpoints.Calls;
using Integration.Api.Endpoints.Connections;
using Integration.Api.Endpoints.Connectors;
using Integration.Api.Endpoints.Inbound;
using Integration.Api.Endpoints.Overview;
using Integration.Api.Endpoints.Partners;
using Integration.Api.Endpoints.Secrets;
using Integration.Api.GrpcServices;
using Integration.Api.Permissions;
using Integration.Application;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Infrastructure;
using Integration.Infrastructure.Persistence;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;

const string ApiTitle = "Integration";

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("integration");

builder.Services.ConfigureHttpJsonOptions(options =>
{
    // Strict numbers (ints typed as `integer` in OpenAPI) and enums as their names (Enabled, Masked, Sync, …).
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddServiceApiDocs(ApiTitle,
    "Integration service: connectors to third parties, their connections in this environment (settings, write-only secrets, "
    + "policies, enable/disable, test) and which connection serves each capability. Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`); "
    + "changes need If-Match (the ETag) and every POST an Idempotency-Key.");

// Connectors are compiled in (docs/plans/INTEGRATION-PLAN.md D5); the registry checks them at start.
builder.Services.AddConnector<MockPartnerConnector>();
builder.Services.AddIntegrationApplication(enforceAllowedHosts: !builder.Environment.IsDevelopment());
builder.Services.AddIntegrationInfrastructure(builder.Configuration);
builder.Services.AddIntegrationSeeding(builder.Configuration);
// Every endpoint needs a valid access token from the Identity service (BB.Security); health and OpenAPI opt out.
builder.Services.AddPlatformAuthentication(builder.Configuration);
// Every endpoint also needs a permission: declared here (the only Integration host that publishes a manifest).
builder.Services.AddPlatformAuthorization(builder.Configuration, IntegrationPermissions.Declare);
// Capability services for other services (gRPC, service tokens, audience "integration") on their own port (Grpc:Port,
// 8081 in containers, 5084 locally): integration.v1.PartyVerification, run by the shared invoke pipeline (§7).
builder.AddPlatformGrpcServer();

var app = builder.Build();

// `dotnet Integration.Api.dll --migrate` brings the INTEGRATION schema up to date and exits (Helm pre-install/pre-upgrade
// Job). Pods only migrate on start in Development.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateIntegrationDatabaseAsync();
    return;
}

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    await app.Services.MigrateIntegrationDatabaseAsync();
}

app.MapServiceApiDocs(ApiTitle);
app.UsePlatformAuthentication();
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "integration" })).ExcludeFromDescription().AllowAnonymous();
app.MapPlatformReadiness();
app.MapOverviewEndpoints();
app.MapConnectorEndpoints();
app.MapConnectionEndpoints();
app.MapBindingEndpoints();
app.MapSecretEndpoints();
app.MapCallEndpoints();
app.MapAsyncRequestEndpoints();
app.MapPartnerEndpoints();
app.MapInboundEndpoints();
app.MapPlatformGrpcService<PartyVerificationGrpcService>().RequireServiceCaller(CapabilityCalls.Scope);
app.VerifyEveryEndpointRequiresAPermission();

app.Run();

/// <summary>The entry point, for WebApplicationFactory in Integration.IntegrationTests.</summary>
public partial class Program;
