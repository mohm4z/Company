using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Platform.Authorization.Client.Enforcement;
using Inventory.Application.Permissions;

namespace Inventory.Worker.Tests;

/// <summary>
/// The job management API as Inventory.Worker serves it (docs/plans/BACKGROUND-JOBS-PLAN.md §8): its routes and permissions, the
/// OpenAPI document the frontend generates its client from, and 401 without a token through the real JWT setup. The
/// API's behaviour (Oracle, Hangfire) is tested in BB.Jobs.Tests.
/// </summary>
public sealed class ManagementApiSurfaceTests
{
    private static readonly (string Method, string Route, string OperationId)[] Routes =
    [
        ("GET", "/jobs/{service}/summary", "GetJobsSummary"),
        ("GET", "/jobs/{service}/definitions", "ListJobDefinitions"),
        ("GET", "/jobs/{service}/definitions/{id}", "GetJobDefinition"),
        ("POST", "/jobs/{service}/definitions/{id}/runs", "StartJobRun"),
        ("POST", "/jobs/{service}/definitions/{id}/pause", "PauseJobDefinition"),
        ("POST", "/jobs/{service}/definitions/{id}/resume", "ResumeJobDefinition"),
        ("GET", "/jobs/{service}/runs", "ListJobRuns"),
        ("GET", "/jobs/{service}/runs/{runId}", "GetJobRun"),
        ("POST", "/jobs/{service}/runs/{runId}/retry", "RetryJobRun"),
        ("POST", "/jobs/{service}/runs/{runId}/cancel", "CancelJobRun"),
    ];

    [Fact]
    public async Task Reads_need_View_or_Manage_and_actions_need_Manage()
    {
        await using var host = WorkerTestHost.Build();
        host.App.UseInventoryWorker();

        var endpoints = ((IEndpointRouteBuilder)host.App).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/jobs/", StringComparison.Ordinal) == true)
            .ToDictionary(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Single(), e.RoutePattern.RawText!));

        Assert.Equal(Routes.Select(r => (r.Method, r.Route)).Order(), endpoints.Keys.Order());
        foreach (var (method, route, _) in Routes)
        {
            var required = endpoints[(method, route)].GetRequiredPermissions();
            Assert.Equal(method == "GET" ? [InventoryPermissions.JobsView, InventoryPermissions.JobsManage] : [InventoryPermissions.JobsManage], required);
        }
    }

    [Fact]
    public async Task The_OpenAPI_document_describes_every_route_under_jobs_service_with_strict_types()
    {
        await using var host = WorkerTestHost.Build(testServer: true);
        host.App.UseInventoryWorker();
        await host.App.StartAsync();
        using var client = host.App.GetTestClient();

        var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal("Inventory jobs", root.GetProperty("info").GetProperty("title").GetString());

        var paths = root.GetProperty("paths");
        foreach (var (method, route, operationId) in Routes)
        {
            var operation = paths.GetProperty(route).GetProperty(method.ToLowerInvariant());
            Assert.Equal(operationId, operation.GetProperty("operationId").GetString());
            Assert.Equal("Jobs", operation.GetProperty("tags")[0].GetString());
            var parameters = operation.GetProperty("parameters").EnumerateArray().ToList();
            Assert.Contains(parameters, p => p.GetProperty("name").GetString() == "service" && p.GetProperty("in").GetString() == "path");
            if (method == "POST")
            {
                var key = Assert.Single(parameters, p => p.GetProperty("name").GetString() == "Idempotency-Key");
                Assert.True(key.GetProperty("required").GetBoolean(), $"{operationId}: Idempotency-Key must be required.");
            }

            var responses = operation.GetProperty("responses");
            Assert.True(responses.TryGetProperty("401", out _) && responses.TryGetProperty("403", out _) && responses.TryGetProperty("404", out _), operationId);
        }

        Assert.Equal(
            Routes.Select(r => r.Route).Distinct().Order(StringComparer.Ordinal),
            paths.EnumerateObject().Select(p => p.Name).Where(p => p.StartsWith("/jobs/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        // Strict numbers (no `integer | string`) and enums by name, for the generated TS client.
        var schemas = root.GetProperty("components").GetProperty("schemas");
        Assert.Equal("integer", schemas.GetProperty("JobsSummaryDto").GetProperty("properties").GetProperty("running").GetProperty("type").GetString());
        Assert.Equal("integer", schemas.GetProperty("JobRunDto").GetProperty("properties").GetProperty("attempt").GetProperty("type").GetString());
        Assert.Equal(
            ["Scheduled", "Queued", "Running", "Succeeded", "Skipped", "Failed", "Cancelled"],
            schemas.GetProperty("JobRunState").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Contains("Recurring", schemas.GetProperty("JobTrigger").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Contains("OnDemand", schemas.GetProperty("JobKind").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        var runs = paths.GetProperty("/jobs/{service}/runs").GetProperty("get").GetProperty("parameters").EnumerateArray()
            .ToDictionary(p => p.GetProperty("name").GetString()!);
        Assert.Equal(["service", "page", "pageSize", "definitionId", "state", "trigger", "fromUtc", "toUtc"], runs.Keys);
        Assert.Equal("array", runs["state"].GetProperty("schema").GetProperty("type").GetString());
        Assert.Equal("integer", runs["pageSize"].GetProperty("schema").GetProperty("type").GetString());

        // Swagger UI in Development.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/swagger/index.html", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task A_request_without_a_token_gets_401()
    {
        await using var host = WorkerTestHost.Build(testServer: true);
        host.App.UseInventoryWorker();
        await host.App.StartAsync();
        using var client = host.App.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/jobs/inventory/summary", UriKind.Relative))).StatusCode);
        using var post = new HttpRequestMessage(HttpMethod.Post, "/jobs/inventory/definitions/inventory.messaging.purge/runs") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        post.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(post)).StatusCode);
    }
}
