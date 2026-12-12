using BB.Observability;
using Workflow.Api;
using Workflow.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
// This call and UsePlatformObservability below stay in this file: the platform's architecture tests read them here.
builder.AddPlatformObservability("workflow");
// Everything else the service registers and maps is in WorkflowHost, where a test can host the same service.
builder.AddWorkflowService();

var app = builder.Build();

// `dotnet Workflow.Api.dll --migrate` brings the WORKFLOW schema up to date and exits. The Helm chart runs it once per
// release, as a pre-install/pre-upgrade Job, before any new pod starts; pods only migrate in Development.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateWorkflowDatabaseAsync();
    return;
}

app.UsePlatformObservability();

if (app.Environment.IsDevelopment())
{
    // Dev convenience: bring the WORKFLOW schema up to date on start. Other environments run migrations in the pipeline.
    await app.Services.MigrateWorkflowDatabaseAsync();
}

app.MapWorkflowService();

app.Run();
