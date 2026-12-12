using BB.Infrastructure.Health;
using BB.Observability;
using BB.Security;
using Integration.Application;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Infrastructure;
using Integration.Infrastructure.Inbound;
using Integration.Infrastructure.Inbound.Queries;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;

// Integration.Gateway: the only public Integration host (docs/plans/INTEGRATION-PLAN.md D12): partner webhooks (I5) and partner
// queries (I6, answered through Sales' internal gRPC API with the Gateway's service token, D15), with API key + HMAC (D13).
// No OpenAPI or Swagger at all; problem bodies carry no detail.
var builder = WebApplication.CreateBuilder(args);
builder.AddPlatformObservability("integration-gateway");

// The webhook endpoint reads at most 256 KB; Kestrel refuses anything larger before it is buffered.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize =
    (builder.Configuration.GetSection(GatewayOptions.SectionName).Get<GatewayOptions>() ?? new GatewayOptions()).MaxBodyBytes + 1L);

// The partner's address for the IP allow-list comes from the ingress (X-Forwarded-For), trusted only from the networks in
// "ForwardedHeaders" (BB.Security.TrustedProxyOptions; loopback by default).
builder.Services.Configure<ForwardedHeadersOptions>(options => options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
builder.Services.AddTrustedProxies();
// Behind an ingress with no trusted proxy every partner would seem to call from the ingress: the IP allow-lists would
// refuse everyone (or, listing the ingress, let everyone in). Refuse to start like that outside Development.
builder.Services.AddOptions<TrustedProxyOptions>()
    .Bind(builder.Configuration.GetSection(TrustedProxyOptions.SectionName))
    .Validate<IHostEnvironment>(
        (proxies, environment) => environment.IsDevelopment() || proxies.IsConfigured,
        $"{TrustedProxyOptions.SectionName}: list the ingress controller's pod network in KnownNetworks (or the ingress in KnownProxies), "
        + "or set DirectClients when partners connect to the Gateway directly. Without it the partners' IP allow-lists cannot work.")
    .ValidateOnStart();

builder.Services.AddConnector<MockPartnerConnector>();
builder.Services.AddIntegrationApplication(enforceAllowedHosts: !builder.Environment.IsDevelopment());
builder.Services.AddIntegrationInfrastructure(builder.Configuration);
builder.Services.AddIntegrationGateway(builder.Configuration);

var app = builder.Build();
app.UseForwardedHeaders();
app.UsePlatformObservability();

// Liveness and readiness (Oracle reachable). Migrations belong to Integration.Api.
app.MapGet("/health", () => TypedResults.Ok(new { status = "ok", service = "integration-gateway" }));
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(PlatformHealth.ReadinessTag) });
app.MapPartnerWebhooks();
app.MapPartnerQueries();

app.Run();
