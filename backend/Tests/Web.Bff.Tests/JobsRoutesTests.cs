using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Serilog.Events;
using Web.Bff.Errors;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md §9 (phases J6, J8): Web.Bff's own <c>ReverseProxy</c> routes for the job workers, from
/// its appsettings(.Development).json, forward <c>/api/jobs/sales/...</c> to the <c>sales-worker</c> cluster as
/// <c>/jobs/sales/...</c> (and <c>/api/jobs/inventory/...</c> to <c>inventory-worker</c>) with the user's token and
/// <c>X-Forwarded-Prefix: /api</c>, so the worker's links come back under <c>/api</c>. Only the cluster addresses are
/// replaced by a <see cref="FakeWorker"/>.
/// </summary>
public sealed class JobsRoutesTests : IAsyncLifetime
{
    private const string Token = "Bearer user-token";

    private readonly CapturingSink _sink = new();
    private FakeWorker _worker = null!;
    private WebApplication _gateway = null!;

    public async Task InitializeAsync()
    {
        _worker = await FakeWorker.StartAsync();
        _gateway = await StartAsync(_worker.Address);
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _worker.DisposeAsync();
    }

    [Fact]
    public async Task Api_jobs_sales_reaches_the_worker_as_jobs_sales_with_the_token_and_the_api_prefix()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/sales/summary", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("sales-worker", response.Headers.GetValues("X-Upstream-Service").Single());
        Assert.Equal("Web.Bff", response.Headers.GetValues("X-Gateway").Single());
        var seen = Assert.Single(_worker.Seen);
        Assert.Equal("/jobs/sales/summary", seen.Path);
        Assert.Equal("/api", seen.ForwardedPrefix);
        Assert.Equal("/api", seen.PathBase);
        Assert.Equal(Token, seen.Authorization);
    }

    [Fact]
    public async Task Query_strings_pass_through_unchanged()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/sales/runs?state=Failed&state=Cancelled&page=2", Token);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("/jobs/sales/runs", body.GetProperty("path").GetString());
        Assert.Equal("?state=Failed&state=Cancelled&page=2", body.GetProperty("query").GetString());
    }

    [Fact]
    public async Task Run_now_keeps_the_idempotency_key_and_its_status_url_comes_back_under_api()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/jobs/sales/definitions/sales.messaging.purge/runs")
        {
            Content = JsonContent.Create(new { input = new { olderThanDays = 7 } }),
        };
        request.Headers.Add("Authorization", Token);
        request.Headers.Add("Idempotency-Key", "key-1");

        using var response = await _gateway.GetTestClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("/api/jobs/sales/runs/61", response.Headers.Location?.OriginalString);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("/api/jobs/sales/runs/61", body.GetProperty("statusUrl").GetString());
        var seen = Assert.Single(_worker.Seen);
        Assert.Equal("POST", seen.Method);
        Assert.Equal("/jobs/sales/definitions/sales.messaging.purge/runs", seen.Path);
        Assert.Equal("key-1", seen.IdempotencyKey);
    }

    [Fact]
    public async Task Without_a_token_the_gateway_answers_401_and_the_worker_is_not_called()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/sales/summary", authorization: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_worker.Seen);
    }

    [Fact]
    public async Task The_openapi_document_is_public_and_its_server_url_is_the_gateways_api_base()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/sales/openapi/v1.json", authorization: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var seen = Assert.Single(_worker.Seen);
        Assert.Equal("/openapi/v1.json", seen.Path);
        Assert.Equal("/api", seen.PathBase);
        // Paths are /jobs/{service}/...: with the server URL .../api, "Try it out" and orval call /api/jobs/sales/....
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Sales jobs", document.GetProperty("info").GetProperty("title").GetString());
        Assert.Equal("http://localhost/api", document.GetProperty("servers")[0].GetProperty("url").GetString());
    }

    [Fact]
    public async Task The_swagger_ui_is_public_and_reaches_the_workers_swagger()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/sales/swagger/index.html", authorization: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/swagger/index.html", Assert.Single(_worker.Seen).Path);
    }

    [Fact]
    public async Task The_overview_is_not_taken_by_the_proxy_and_uses_the_same_cluster()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/overview", Token, "Sales.Jobs.View");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal("sales", item.GetProperty("service").GetString());
        Assert.Equal("Sales", item.GetProperty("name").GetString());
        Assert.Equal("المبيعات", item.GetProperty("nameAr").GetString());
        Assert.Equal("ok", item.GetProperty("status").GetString());
        Assert.Equal("/jobs/sales/summary", Assert.Single(_worker.Seen).Path);
    }

    [Fact]
    public async Task Api_jobs_inventory_reaches_the_inventory_worker_as_jobs_inventory()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/inventory/runs?page=2", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("inventory-worker", response.Headers.GetValues("X-Upstream-Service").Single());
        var seen = Assert.Single(_worker.Seen);
        Assert.Equal("/jobs/inventory/runs", seen.Path);
        Assert.Equal("/api", seen.ForwardedPrefix);
        Assert.Equal("/api", seen.PathBase);
        Assert.Equal(Token, seen.Authorization);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("?page=2", body.GetProperty("query").GetString());
    }

    [Fact]
    public async Task Inventory_run_now_comes_back_under_api_jobs_inventory()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/jobs/inventory/definitions/inventory.messaging.purge/runs")
        {
            Content = JsonContent.Create(new { input = new { olderThanDays = 7 } }),
        };
        request.Headers.Add("Authorization", Token);
        request.Headers.Add("Idempotency-Key", "key-2");

        using var response = await _gateway.GetTestClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("/api/jobs/inventory/runs/61", response.Headers.Location?.OriginalString);
        Assert.Equal("key-2", Assert.Single(_worker.Seen).IdempotencyKey);
    }

    [Theory]
    [InlineData("/api/jobs/inventory/openapi/v1.json", "/openapi/v1.json")]
    [InlineData("/api/jobs/inventory/swagger/index.html", "/swagger/index.html")]
    public async Task The_inventory_openapi_and_swagger_are_public(string path, string workerPath)
    {
        using var response = await Send(HttpMethod.Get, path, authorization: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("inventory-worker", response.Headers.GetValues("X-Upstream-Service").Single());
        var seen = Assert.Single(_worker.Seen);
        Assert.Equal(workerPath, seen.Path);
        Assert.Equal("/api", seen.PathBase);
    }

    [Fact]
    public async Task Api_jobs_integration_reaches_the_integration_worker_and_the_overview_lists_it_for_its_permission()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/integration/definitions", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("integration-worker", response.Headers.GetValues("X-Upstream-Service").Single());
        Assert.Equal("/jobs/integration/definitions", Assert.Single(_worker.Seen).Path);

        using var overview = await Send(HttpMethod.Get, "/api/jobs/overview", Token, "Integration.Jobs.View");
        var items = (await overview.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        var item = Assert.Single(items);
        Assert.Equal(("integration", "ok", "التكاملات"), (item.GetProperty("service").GetString(), item.GetProperty("status").GetString(), item.GetProperty("nameAr").GetString()));
    }

    [Fact]
    public async Task The_overview_shows_Sales_and_Inventory_to_a_user_who_may_see_both()
    {
        using var response = await Send(HttpMethod.Get, "/api/jobs/overview", Token, "Sales.Jobs.View,Inventory.Jobs.Manage");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Equal(["sales", "inventory"], items.Select(i => i.GetProperty("service").GetString()));
        Assert.Equal(["ok", "ok"], items.Select(i => i.GetProperty("status").GetString()));
        Assert.Equal("المخزون", items[1].GetProperty("nameAr").GetString());
        Assert.Equal("inventory", items[1].GetProperty("summary").GetProperty("service").GetString());
        Assert.Equal(["/jobs/inventory/summary", "/jobs/sales/summary"], _worker.Seen.Select(s => s.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_stopped_worker_is_a_503_problem_with_an_error_id_from_the_gateway()
    {
        await using var gateway = await StartAsync(FakeWorker.ClosedAddress());
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs/sales/summary");
        request.Headers.Add("Authorization", Token);

        using var response = await gateway.GetTestClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.TryGetProperty("errorId", out _));
        Assert.Equal(BffErrorCodes.Service.Unavailable.Code, Assert.Single(problem.GetProperty("codes").EnumerateArray()).GetString());
        var error = Assert.Single(_sink.Events, e => e.Level >= LogEventLevel.Error);
        Assert.Equal("sales-worker", CapturingSink.Scalar(error, "Cluster"));
    }

    [Theory]
    [InlineData("sales", "http://localhost:5088/")]
    [InlineData("inventory", "http://localhost:5072/")]
    [InlineData("integration", "http://localhost:5082/")]
    public void A_worker_cluster_is_the_container_in_production_and_its_local_port_in_development(string service, string development)
    {
        var cluster = $"{service}-worker";

        Assert.Equal($"http://{cluster}:8080/", ClusterAddress(Settings("appsettings.json"), cluster));
        Assert.Equal(development, ClusterAddress(Settings("appsettings.Development.json"), cluster));
    }

    [Fact]
    public void The_overview_lists_Sales_Inventory_then_Integration_with_their_permissions_and_names()
    {
        var workers = Settings("appsettings.json").GetProperty("Jobs").GetProperty("Workers").EnumerateArray().ToList();

        Assert.Equal(
            [
                ("sales", "sales-worker", "Sales.Jobs.View", "Sales.Jobs.Manage", "Sales", "المبيعات"),
                ("inventory", "inventory-worker", "Inventory.Jobs.View", "Inventory.Jobs.Manage", "Inventory", "المخزون"),
                ("integration", "integration-worker", "Integration.Jobs.View", "Integration.Jobs.Manage", "Integrations", "التكاملات"),
            ],
            workers.Select(w => (
                w.GetProperty("Service").GetString(), w.GetProperty("Cluster").GetString(), w.GetProperty("ViewPermission").GetString(),
                w.GetProperty("ManagePermission").GetString(), w.GetProperty("Name").GetString(), w.GetProperty("NameAr").GetString())));
    }

    [Theory]
    [InlineData("jobs-inventory", "/api/jobs/inventory/{**catch-all}", "default", "/api")]
    [InlineData("jobs-inventory-openapi", "/api/jobs/inventory/openapi/{**catch-all}", "anonymous", "/api/jobs/inventory")]
    [InlineData("jobs-inventory-swagger", "/api/jobs/inventory/swagger/{**catch-all}", "anonymous", "/api/jobs/inventory")]
    [InlineData("jobs-integration", "/api/jobs/integration/{**catch-all}", "default", "/api")]
    [InlineData("jobs-integration-openapi", "/api/jobs/integration/openapi/{**catch-all}", "anonymous", "/api/jobs/integration")]
    [InlineData("jobs-integration-swagger", "/api/jobs/integration/swagger/{**catch-all}", "anonymous", "/api/jobs/integration")]
    public void The_inventory_and_integration_routes_are_the_sales_routes_for_their_worker(string route, string path, string policy, string removedPrefix)
    {
        var routes = Settings("appsettings.json").GetProperty("ReverseProxy").GetProperty("Routes");
        var service = route.Split('-')[1];
        var inventory = routes.GetProperty(route);
        var sales = routes.GetProperty(route.Replace(service, "sales", StringComparison.Ordinal));

        Assert.Equal($"{service}-worker", inventory.GetProperty("ClusterId").GetString());
        Assert.Equal(path, inventory.GetProperty("Match").GetProperty("Path").GetString());
        Assert.Equal(policy, inventory.GetProperty("AuthorizationPolicy").GetString());
        Assert.Equal(removedPrefix, inventory.GetProperty("Transforms")[0].GetProperty("PathRemovePrefix").GetString());
        // Every transform as Sales' (token, X-Forwarded-*, prefix /api, gateway headers), with the worker's name.
        Assert.Equal(
            sales.GetProperty("Transforms").GetRawText().Replace("sales", service, StringComparison.Ordinal),
            inventory.GetProperty("Transforms").GetRawText());
    }

    private static JsonElement Settings(string file) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file))).RootElement;

    private static string ClusterAddress(JsonElement settings, string cluster) => settings.GetProperty("ReverseProxy").GetProperty("Clusters")
        .GetProperty(cluster).GetProperty("Destinations").GetProperty("primary").GetProperty("Address").GetString()!;

    private Task<WebApplication> StartAsync(string workerAddress) =>
        JobsGateway.StartAsync(_sink, new Dictionary<string, string?>
        {
            ["ReverseProxy:Clusters:sales-worker:Destinations:primary:Address"] = workerAddress,
            ["ReverseProxy:Clusters:inventory-worker:Destinations:primary:Address"] = workerAddress,
            ["ReverseProxy:Clusters:integration-worker:Destinations:primary:Address"] = workerAddress,
        }, useBffSettings: true);

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string? authorization, string? permissions = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (authorization is not null)
        {
            request.Headers.Add("Authorization", authorization);
        }

        if (permissions is not null)
        {
            request.Headers.Add(TestUser.PermissionsHeader, permissions);
        }

        return _gateway.GetTestClient().SendAsync(request);
    }
}
