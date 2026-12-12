using System.Text.Json.Serialization;
using BB.Observability;
using BB.Redis.DataProtection;
using BB.Security;
using BB.Web;
using Identity.Api.Endpoints.Account;
using Identity.Api.Endpoints.Connect;
using Identity.Api.Endpoints.Users;
using Identity.Api.OpenIdConnect;
using Identity.Api.Authorization;
using Identity.Api.Seeding;
using Identity.Application;
using Identity.Domain.Users.Policies;
using Identity.Infrastructure;
using Identity.Infrastructure.Persistence;
using Platform.Authorization.Client;

const string ApiTitle = "Identity";

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("identity");

var identitySection = builder.Configuration.GetSection(IdentityServerOptions.SectionName);
var identityOptions = identitySection.Get<IdentityServerOptions>() ?? new IdentityServerOptions();
builder.Services.Configure<IdentityServerOptions>(identitySection);

// Strict numbers: the OpenAPI document then types ints as `integer` (not `integer | string`) for the generated TS client.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddServiceApiDocs(ApiTitle,
    "Identity service: users, local sign-in and the OpenID Connect server (our own tokens). Errors are RFC 9457 problem details with catalog error codes (`codes`, `details`). "
    + "The /users API needs a bearer access token from this server.");
builder.Services.AddIdentityApplication(
    identitySection.GetSection("PasswordPolicy").Get<PasswordPolicy>() ?? new PasswordPolicy(),
    identitySection.GetSection("LockoutPolicy").Get<LockoutPolicy>() ?? new LockoutPolicy());
builder.Services.AddIdentityInfrastructure(builder.Configuration);
// The signed-in admin of a /users request (from the access token validated by this server), e.g. as the audit actor.
builder.Services.AddCurrentUser();
// The company.identity sign-in cookie: its own Data Protection key ring in the Coordination Redis ({env}:dp:identity),
// never shared with Web.Bff, so any Identity pod reads it (docs/plans/CACHING-REALTIME-PLAN.md §8).
builder.Services.AddPlatformDataProtection(builder.Configuration, builder.Environment, "Company.Identity", "identity");
builder.Services.AddSessionCookie(identityOptions.RequireHttps);
builder.Services.AddIdentityOpenIdConnectServer(identityOptions, builder.Environment);
// The /users API needs permissions: declared here (manifest to Authorization), checked from the Kafka snapshot cache.
builder.Services.AddPlatformAuthorization(builder.Configuration, IdentityPermissions.Declare);

var app = builder.Build();

// Round-2 A-09: `dotnet Identity.Api.dll --migrate` brings the IDENTITY schema up to date and exits. The Helm chart runs it
// once per release, as a pre-install/pre-upgrade Job, before any new pod starts; pods only migrate in Development.
// Round-3 A-02: the seed (first administrator, Web.Bff's OpenID client) runs there too, once per release.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateIdentityDatabaseAsync();
    await app.Services.SeedIdentityAsync(identityOptions);
    return;
}

app.UsePlatformObservability();
app.UseGatewayForwardedHeaders();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    // Dev convenience: bring the IDENTITY schema up to date and seed it on start (one process). Other environments do
    // both in the --migrate Job.
    await app.Services.MigrateIdentityDatabaseAsync();
    await app.Services.SeedIdentityAsync(identityOptions);
}

app.MapServiceApiDocs(ApiTitle);
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "identity" })).ExcludeFromDescription();
app.MapPlatformReadiness();
app.MapAccountEndpoints();
app.MapConnectEndpoints();
app.MapUserEndpoints();

app.Run();
