using BB.Infrastructure.Health;
using BB.Messaging.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Audit.Client.Capture;
using Workflow.Api;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The host of Program.cs, built through <c>WorkflowHost</c> on a database the test names (docs/plans/WORKFLOW-PLAN.md §9.1).
/// The host is built and mapped but never started: Kafka and the identity server are named, never reached.
/// </summary>
public class WorkflowHostTests
{
    [Fact]
    public async Task The_real_service_is_hosted_on_the_database_a_test_names()
    {
        // One open connection keeps the in-memory database alive for the life of the test.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        // The shipped appsettings.json lies next to this assembly; an environment of its own keeps the Development file out.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        // What a deployment adds to the shipped file, but for the connection string: the test names the database.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = "kafka.invalid:9092",
            ["Authentication:Authority"] = "https://identity.invalid/",
        });
        // As in Development: every registration is checked when the host is built.
        builder.Host.UseDefaultServiceProvider(provider =>
        {
            provider.ValidateScopes = true;
            provider.ValidateOnBuild = true;
        });

        builder.AddWorkflowService((_, options) => options.UseSqlite(connection));
        await using var app = builder.Build();
        app.MapWorkflowService();

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();

        Assert.Contains("Sqlite", db.Database.ProviderName, StringComparison.Ordinal);
        Assert.True(await db.Database.EnsureCreatedAsync());
        // The same service on another database: the audit and the outbox still take part in every save.
        Assert.Equal(
            new[] { typeof(AuditSaveChangesInterceptor), typeof(OutboxSaveChangesInterceptor) },
            db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.Interceptors!.Select(interceptor => interceptor.GetType()));
        // A database made from the model has no migration applied: readiness asks whether it answers, not for its schema.
        var ready = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(check => check.Tags.Contains(PlatformHealth.ReadinessTag))
            .Select(check => check.Name)
            .ToList();
        Assert.Contains("database", ready);
        Assert.DoesNotContain("schema", ready);
        Assert.Contains(
            "/health",
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText));
    }
}
