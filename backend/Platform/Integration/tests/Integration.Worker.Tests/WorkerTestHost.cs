using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Integration.Worker.Tests;

/// <summary>
/// The worker as <c>Program.cs</c> builds it (<see cref="IntegrationWorkerHost.AddIntegrationWorker"/>), in Development so the
/// container is validated on build (every registered service can be created, scopes respected). Built, never started:
/// nothing connects to Oracle, Kafka or Redis. Disposing it also resets Hangfire's static log provider, which otherwise
/// keeps pointing at the disposed host's logger factory (docs/plans/BACKGROUND-JOBS-PLAN.md J3 "Notes for J4").
/// </summary>
public sealed class WorkerTestHost : IAsyncDisposable
{
    private readonly string _contentRoot;

    private WorkerTestHost(WebApplication app, IReadOnlyList<ServiceDescriptor> registrations, string contentRoot)
    {
        App = app;
        Registrations = registrations;
        _contentRoot = contentRoot;
    }

    /// <summary>The service registrations as the builder had them, to check what is registered without creating it.</summary>
    public IReadOnlyList<ServiceDescriptor> Registrations { get; }

    public WebApplication App { get; }

    public IServiceProvider Services => App.Services;

    /// <param name="settings">Configuration on top of the test values.</param>
    /// <param name="environment">
    /// The host environment; Development (the default) also validates the container on build. Production checks what a
    /// real deployment gets (e.g. no diagnostic job).
    /// </param>
    /// <param name="testServer">
    /// Serve on a test server, with every hosted service removed (no Hangfire server, outbox publisher, Kafka consumer):
    /// for requests that need neither Oracle nor Kafka (the OpenAPI document, 401s).
    /// </param>
    public static WorkerTestHost Build(Dictionary<string, string?>? settings = null, bool testServer = false, string environment = "Development")
    {
        // An empty content root: the worker's own appsettings files stay out of the test.
        var contentRoot = Directory.CreateTempSubdirectory("integration-worker-tests-").FullName;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            ApplicationName = typeof(IntegrationWorkerHost).Assembly.GetName().Name,
            ContentRootPath = contentRoot,
        });

        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:IntegrationDb"] = "User Id=INTEGRATION;Password=unused;Data Source=localhost:1/NONE",
            ["Kafka:BootstrapServers"] = "localhost:1",
            ["Kafka:ClientId"] = "integration-worker",
            ["Kafka:ConsumerGroupId"] = "integration-service",
            ["Integration:Secrets:Keys:0:Id"] = "test-1",
            ["Integration:Secrets:Keys:0:Key"] = "dGVzdC1vbmx5LWludGVncmF0aW9uLWtleS0zMmJ5dGU=",
            ["Integration:Secrets:Keys:0:Active"] = "true",
            ["Authentication:Authority"] = "http://localhost:1/",
            ["Authentication:RequireHttpsMetadata"] = "false",
            ["Redis:Environment"] = "test",
            ["Redis:Cache:ConnectionString"] = "localhost:1",
            ["Redis:Coordination:ConnectionString"] = "localhost:1",
            ["Observability:Elasticsearch:Enabled"] = "false",
        };
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.AddIntegrationWorker();
        List<ServiceDescriptor> registrations = [.. builder.Services];
        if (testServer)
        {
            builder.WebHost.UseTestServer();
            builder.Services.RemoveAll<IHostedService>();
        }

        return new WorkerTestHost(builder.Build(), registrations, contentRoot);
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Hangfire.Logging.LogProvider.SetCurrentLogProvider(null);
        try
        {
            Directory.Delete(_contentRoot, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder left behind is harmless.
        }
    }
}
