using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Workflow.Api;

namespace Workflow.IntegrationTests;

/// <summary>
/// The HTTP API of the service as one OpenAPI document (docs/api/openapi.json), for systems that generate their
/// client from it. The file is what the running service answers at /openapi/v1.json, and this test holds it
/// against the service, so an endpoint cannot change without the file. To write it again: run the tests with
/// WORKFLOW_WRITE_API_FILES=1.
/// </summary>
public sealed class OpenApiFileTests
{
    private static readonly JsonSerializerOptions Text = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public async Task The_file_says_what_the_service_answers()
    {
        var document = JsonNode.Parse(await ServedAsync())!.AsObject();
        // Where the service runs is not part of its contract.
        document.Remove("servers");
        var built = document.ToJsonString(Text).ReplaceLineEndings("\n") + "\n";
        var path = FilePath();
        if (Environment.GetEnvironmentVariable("WORKFLOW_WRITE_API_FILES") == "1")
        {
            await File.WriteAllTextAsync(path, built);
        }

        Assert.True(File.Exists(path), $"{path} is missing: run the tests once with WORKFLOW_WRITE_API_FILES=1.");
        Assert.Equal(built, (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n"));

        var paths = document["paths"]!.AsObject();
        Assert.Contains("/v1/cases", paths.Select(entry => entry.Key));
        Assert.Contains("/v1/migrations/{id}/execute", paths.Select(entry => entry.Key));
        Assert.Contains("/v1/queues", paths.Select(entry => entry.Key));
    }

    private static async Task<string> ServedAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = "kafka.invalid:9092",
            ["Kafka:AllowPlaintext"] = "true",
            ["Authentication:Authority"] = "https://identity.invalid/",
        });
        builder.AddWorkflowService((_, options) => options.UseSqlite(connection));
        // Only the web server runs: the document needs no worker, no consumer and no broker.
        foreach (var worker in builder.Services
            .Where(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Name != "GenericWebHostService")
            .ToList())
        {
            builder.Services.Remove(worker);
        }

        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapWorkflowService();
        await app.StartAsync();
        try
        {
            return await app.GetTestClient().GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative));
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static string FilePath()
    {
        // A build with --artifacts-path puts the test binaries outside the source tree; this variable then names it.
        if (Environment.GetEnvironmentVariable("COMPANY_BACKEND_ROOT") is { Length: > 0 } root)
        {
            return Path.Combine(root, "Platform", "Workflow", "docs", "api", "openapi.json");
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Company.sln")))
            {
                return Path.Combine(directory.FullName, "Platform", "Workflow", "docs", "api", "openapi.json");
            }
        }

        throw new InvalidOperationException("Company.sln not found above " + AppContext.BaseDirectory);
    }
}
