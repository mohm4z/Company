using BB.Observability;
using BB.Security;
using Platform.Authorization.Client;
using Web.Bff.Auth;
using Web.Bff.ClientErrors;
using Web.Bff.Ingress;
using Web.Bff.Jobs;
using Web.Bff.RateLimiting;
using Web.Bff.Routes;

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("web-bff");

// API gateway for the React app: every service is exposed under /api/<service>/... and forwarded with YARP.
// Routes and service addresses live in the "ReverseProxy" section of appsettings.
// /api/* needs a valid access token here (fast reject) and again in each service (BB.Security).
// /identity/connect/authorize and /identity/account/* reach Identity for the browser's sign-in (same origin as the SPA).
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
builder.Services.AddBffAuth(builder.Configuration, builder.Environment);
// Its own copy of every user's permissions (Kafka snapshot topic) for /bff/auth/me. Declares none itself.
builder.Services.AddPlatformAuthorization(builder.Configuration);
builder.Services.AddAuthRateLimiting(builder.Configuration);
// JavaScript errors of signed-in users, written as web-frontend documents (docs/plans/LOGGING-PLAN.md §10 "Browser errors").
builder.AddClientErrorReporting();
// Behind the ingress (nginx in docker-compose.multipod.yml, the Kubernetes ingress in production): X-Forwarded-For /
// -Proto / -Host, trusted only from loopback and the "ForwardedHeaders" networks, so the per-IP sign-in limits count
// each browser instead of the ingress (Ingress/IngressForwardedHeaders.cs).
builder.Services.AddIngressForwardedHeaders();
// GET /api/jobs/overview: every job worker's summary in one call (docs/plans/BACKGROUND-JOBS-PLAN.md §9). The workers
// themselves are proxied like any service, under /api/jobs/<service>/... (routes jobs-<service>*).
builder.Services.AddJobsOverview(builder.Configuration);

var app = builder.Build();

app.UsePlatformObservability();
app.UseIngressForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    // One Swagger page for every service behind the gateway (/swagger), with a dropdown per service.
    // Each document comes from the service itself through its route; "Try it out" calls go through the gateway too.
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/api/sales/openapi/v1.json", "Sales");
        options.SwaggerEndpoint("/api/inventory/openapi/v1.json", "Inventory");
        options.SwaggerEndpoint("/api/identity/openapi/v1.json", "Identity");
        options.SwaggerEndpoint("/api/authz/openapi/v1.json", "Authorization");
        options.SwaggerEndpoint("/api/audit/openapi/v1.json", "Audit");
        options.SwaggerEndpoint("/api/jobs/sales/openapi/v1.json", "Sales jobs");
        options.SwaggerEndpoint("/api/jobs/inventory/openapi/v1.json", "Inventory jobs");
        options.SwaggerEndpoint("/api/workflow/openapi/v1.json", "Workflow");
        options.SwaggerEndpoint("/api/jobs/integration/openapi/v1.json", "Integration jobs");
        options.SwaggerEndpoint("/api/integration/openapi/v1.json", "Integration");
        options.RoutePrefix = "swagger";
        options.DocumentTitle = "Company APIs";
        options.DisplayRequestDuration();
    });
}

app.UsePlatformAuthentication();
// After authentication: the client-errors policy is per signed-in user. The account of a password post is read first,
// so the sign-in limit counts per account, not per (shared) IP address (round-2 A-07).
app.UseMiddleware<SignInAccountReader>();
app.UseRateLimiter();

app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "web-bff" })).AllowAnonymous();
app.MapPlatformReadiness();
app.MapBffAuthEndpoints();
app.MapClientErrorEndpoints();
app.MapJobsOverviewEndpoints();
// Proxy failures (service down, refused, timed out) become 502 / 503 / 504 problems with an error id.
app.MapGatewayProxy();

app.Run();
