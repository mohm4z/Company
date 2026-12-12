using Integration.Worker;

// Integration.Worker (docs/plans/INTEGRATION-PLAN.md D21): the consumer of integration.requests.v1 and the retry pump (I4), the
// inbound pump (I5), the Integration outbox publisher, and the purge jobs on BB.Jobs with their management API (I9).
var builder = WebApplication.CreateBuilder(args);
builder.AddIntegrationWorker();

var app = builder.Build();

// `dotnet Integration.Worker.dll --migrate`: the INTEGRATION EF migrations, then the HF_ objects, and exit. The Helm chart
// runs it as the worker release's pre-install/pre-upgrade Job, after integration-api's release.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateAsync();
    return;
}

if (app.Environment.IsDevelopment())
{
    // Dev convenience, like Integration.Api: bring the schema and the job storage up to date on start.
    await app.Services.MigrateAsync();
}

app.UseIntegrationWorker();
app.Run();
