using BB.Observability;
using BB.Security;
using Notification.Api;

var builder = WebApplication.CreateBuilder(args);
// Technical logs (ILogger -> ECS -> Elasticsearch / stdout) and the request line: docs/plans/LOGGING-PLAN.md.
builder.AddPlatformObservability("notification");

// Realtime to clients (docs/plans/CACHING-REALTIME-PLAN.md §6): the SignalR hub at /hubs/notification with the Redis backplane,
// the Kafka consumer of notification.realtime.v1, the topic manifests and the permission cache for subscriptions.
// No HTTP API and no database in v1.
builder.Services.AddNotificationService(builder.Configuration);

var app = builder.Build();

app.UsePlatformObservability();
app.UsePlatformAuthentication();
app.MapNotificationEndpoints();

app.Run();
