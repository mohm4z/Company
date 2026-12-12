using BB.Observability;

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout), problem details and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("payments");

var app = builder.Build();

app.UsePlatformObservability();

app.Run();
