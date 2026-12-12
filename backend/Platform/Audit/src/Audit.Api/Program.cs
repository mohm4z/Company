using System.Text.Json.Serialization;
using Audit.Api.Endpoints.AuditRecords;
using Audit.Api.Endpoints.AuditUsers;
using Audit.Api.Permissions;
using Audit.Application;
using Audit.Infrastructure;
using Audit.Infrastructure.Persistence;
using BB.Observability;
using BB.Security;
using BB.Web;
using Platform.Authorization.Client;
using Platform.Authorization.Client.Enforcement;

const string ApiTitle = "Audit";

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("audit");

// Strict numbers: the OpenAPI document then types ints as `integer` (not `integer | string`) for the generated TS client.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddServiceApiDocs(ApiTitle,
    "Audit service: who did what, when, in every service. Stores Identity's security events (sign-ins, failed sign-ins, "
    + "lockouts, password changes, ended sessions) and the data changes (create, update, delete) of every "
    + "service. Read only: records cannot be changed or deleted. Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`).");
builder.Services.AddAuditApplication();
builder.Services.AddAuditInfrastructure(builder.Configuration);
// A valid access token from Identity (BB.Security), then a permission per endpoint, checked like in every other service.
builder.Services.AddPlatformAuthentication(builder.Configuration);
builder.Services.AddPlatformAuthorization(builder.Configuration, AuditPermissions.Declare);

var app = builder.Build();

// Round-2 A-09: `dotnet Audit.Api.dll --migrate` brings the AUDIT schema up to date and exits. The Helm chart runs it
// once per release, as a pre-install/pre-upgrade Job, before any new pod starts; pods only migrate in Development.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateAuditDatabaseAsync();
    return;
}

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    // Dev convenience: bring the AUDITLOG schema up to date on start. Other environments run migrations in the pipeline.
    await app.Services.MigrateAuditDatabaseAsync();
}

app.MapServiceApiDocs(ApiTitle);
app.UsePlatformAuthentication();
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "audit" })).ExcludeFromDescription().AllowAnonymous();
app.MapPlatformReadiness();
app.MapAuditRecordEndpoints();
app.MapAuditUserEndpoints();
app.VerifyEveryEndpointRequiresAPermission();

app.Run();
