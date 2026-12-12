using System.Text.Json.Serialization;
using MockPartner;

// The mock partner: a fake third party for the Integration service's reference flows (docs/plans/INTEGRATION-PLAN.md §16).
var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("CI"))
{
    throw new InvalidOperationException("MockPartner is a development and CI tool; it refuses to run in " + builder.Environment.EnvironmentName + ".");
}

builder.Services.AddOptions<MockPartnerOptions>().Bind(builder.Configuration.GetSection(MockPartnerOptions.SectionName))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "MockPartner:ApiKey is required.")
    .ValidateOnStart();
builder.Services.AddSingleton<MockPartnerState>();
// The Gateway, for /admin/send-webhook (the address comes from MockPartner:Webhook:GatewayUrl).
builder.Services.AddHttpClient(WebhookSender.ClientName);
builder.Services.AddSingleton<WebhookSender>();
// ... and for /admin/query-customer (phase I6), the same client, key and secret.
builder.Services.AddSingleton<QuerySender>();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase)));

var app = builder.Build();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "mockpartner" }));
app.MapVendorEndpoints();
app.MapAdminEndpoints();
app.Run();
