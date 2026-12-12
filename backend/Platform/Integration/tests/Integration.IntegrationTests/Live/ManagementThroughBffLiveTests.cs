using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Forwarder;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I7 exit (docs/plans/INTEGRATION-PLAN.md §11, §12): every management route called through Web.Bff's integration routes
/// (read from <c>BFF/Web.Bff/appsettings.json</c>) to a real Integration.Api on the local Oracle, as an admin (every
/// Integration permission) and as a View-only user. Reads answer both with the same data and only the admin gets
/// <c>actions</c>; every change is refused to the View-only user (403) and reaches its handler for the admin (targets
/// that do not exist, so nothing shared is changed). Without a token the gateway refuses; the OpenAPI document is public
/// and types every answer.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class ManagementThroughBffLiveTests(LiveStack stack) : IAsyncLifetime
{
    private const string Admin = "Integration.Connections.View,Integration.Connections.Manage,Integration.Secrets.Manage,Integration.Payloads.View,Integration.Messages.Replay";
    private const string Viewer = "Integration.Connections.View";
    private const string NoSuch = "i7-no-such";

    private WebApplication? _gateway;

    public async Task InitializeAsync()
    {
        if (stack.A is not null)
        {
            _gateway = await StartGatewayAsync(stack.A);
        }
    }

    public async Task DisposeAsync()
    {
        if (_gateway is not null)
        {
            await _gateway.DisposeAsync();
        }
    }

    private static readonly string[] Reads =
    [
        "/api/integration/overview",
        "/api/integration/connectors",
        "/api/integration/connections",
        "/api/integration/connections/mockpartner",
        "/api/integration/connections/mockpartner/effective",
        "/api/integration/bindings",
        "/api/integration/callers",
        "/api/integration/calls?pageSize=5",
        "/api/integration/async-requests?pageSize=5",
        "/api/integration/inbound?pageSize=5",
        "/api/integration/partners",
    ];

    [IntegrationLiveFact]
    public async Task Every_read_route_answers_the_admin_and_the_View_only_user_and_actions_follow_the_permissions()
    {
        foreach (var path in Reads)
        {
            using var asAdmin = await SendAsync(HttpMethod.Get, path, Admin);
            using var asViewer = await SendAsync(HttpMethod.Get, path, Viewer);

            Assert.True(asAdmin.StatusCode == HttpStatusCode.OK, $"admin GET {path}: {(int)asAdmin.StatusCode}");
            Assert.True(asViewer.StatusCode == HttpStatusCode.OK, $"viewer GET {path}: {(int)asViewer.StatusCode}");
            Assert.Equal("integration", asAdmin.Headers.GetValues("X-Upstream-Service").Single());
            var viewerBody = await asViewer.Content.ReadFromJsonAsync<JsonElement>();
            Assert.All(ActionLists(viewerBody), actions => Assert.Equal(0, actions.GetArrayLength()));
        }

        // The details of the first row of each list (when the shared database has one).
        foreach (var (list, id, details) in new[]
                 {
                     ("/api/integration/calls?pageSize=1", "callId", "/api/integration/calls/"),
                     ("/api/integration/async-requests?pageSize=1", "requestId", "/api/integration/async-requests/"),
                     ("/api/integration/inbound?pageSize=1", "receiptId", "/api/integration/inbound/"),
                 })
        {
            using var page = await SendAsync(HttpMethod.Get, list, Viewer);
            var items = (await page.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
            if (items.GetArrayLength() == 0)
            {
                continue;
            }

            var path = details + items[0].GetProperty(id).GetString();
            using var asViewer = await SendAsync(HttpMethod.Get, path, Viewer);
            using var asAdmin = await SendAsync(HttpMethod.Get, path, Admin);
            Assert.True(asViewer.StatusCode == HttpStatusCode.OK, $"viewer GET {path}: {(int)asViewer.StatusCode}");
            Assert.True(asAdmin.StatusCode == HttpStatusCode.OK, $"admin GET {path}: {(int)asAdmin.StatusCode}");
            // Bodies only with ViewPayloads.
            Assert.False((await asViewer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("payloadsVisible").GetBoolean());
            Assert.True((await asAdmin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("payloadsVisible").GetBoolean());
        }

        // A partner's details (the seeded mockpartner partner at least).
        using var partners = await SendAsync(HttpMethod.Get, "/api/integration/partners", Viewer);
        var partnerId = (await partners.Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("id").GetString();
        using var partnerAsViewer = await SendAsync(HttpMethod.Get, "/api/integration/partners/" + partnerId, Viewer);
        using var partnerAsAdmin = await SendAsync(HttpMethod.Get, "/api/integration/partners/" + partnerId, Admin);
        Assert.Equal(HttpStatusCode.OK, partnerAsViewer.StatusCode);
        Assert.Empty((await partnerAsViewer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray());
        Assert.Contains("edit", (await partnerAsAdmin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray().Select(a => a.GetString()));

        // The admin sees what it may do.
        using var overview = await SendAsync(HttpMethod.Get, "/api/integration/overview", Admin);
        var card = (await overview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("connections").EnumerateArray()
            .Single(c => c.GetProperty("id").GetString() == "mockpartner");
        Assert.Contains("test", card.GetProperty("actions").EnumerateArray().Select(a => a.GetString()));
        using var bindings = await SendAsync(HttpMethod.Get, "/api/integration/bindings", Admin);
        Assert.All((await bindings.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray(),
            b => Assert.Contains("edit", b.GetProperty("actions").EnumerateArray().Select(a => a.GetString())));
        using var callers = await SendAsync(HttpMethod.Get, "/api/integration/callers", Viewer);
        Assert.Contains((await callers.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray(), c => c.GetProperty("clientId").GetString() == "sales-api");
    }

    private static readonly (string Method, string Path, string? Body)[] Changes =
    [
        ("PUT", $"/api/integration/connections/{NoSuch}/settings", """{"settings":{}}"""),
        ("PUT", $"/api/integration/connections/{NoSuch}/policies/crm.upsert-customer", """{"timeoutSeconds":5}"""),
        ("PUT", $"/api/integration/connections/{NoSuch}/secrets/ApiKey", """{"value":"not-used"}"""),
        ("POST", $"/api/integration/connections/{NoSuch}/enable", null),
        ("POST", $"/api/integration/connections/{NoSuch}/disable", null),
        ("POST", $"/api/integration/connections/{NoSuch}/test", null),
        ("PUT", $"/api/integration/bindings/{NoSuch}", $$"""{"connectionId":"{{NoSuch}}","enabled":true}"""),
        ("POST", "/api/integration/secrets/re-encrypt", null),
        ("POST", $"/api/integration/async-requests/{Guid.Empty}/replay", null),
        ("POST", $"/api/integration/async-requests/{Guid.Empty}/cancel", null),
        ("POST", $"/api/integration/inbound/{Guid.Empty}/replay", null),
        ("PUT", $"/api/integration/partners/{NoSuch}", """{"connectorId":"","name":""}"""),
        ("POST", $"/api/integration/partners/{NoSuch}/enable", null),
        ("POST", $"/api/integration/partners/{NoSuch}/disable", null),
        ("POST", $"/api/integration/partners/{NoSuch}/keys", "{}"),
        ("POST", $"/api/integration/partners/{NoSuch}/keys/{NoSuch}/revoke", null),
    ];

    [IntegrationLiveFact]
    public async Task Every_change_route_is_refused_to_the_View_only_user_and_reaches_its_handler_for_the_admin()
    {
        foreach (var (method, path, body) in Changes)
        {
            // The re-encrypt call goes without an Idempotency-Key, so the admin's call stops at the 400 and nothing is re-encrypted.
            var key = path.EndsWith("/re-encrypt", StringComparison.Ordinal) ? null : Guid.NewGuid().ToString();

            using var asViewer = await SendAsync(new HttpMethod(method), path, Viewer, body, key);
            using var asAdmin = await SendAsync(new HttpMethod(method), path, Admin, body, key);

            Assert.True(asViewer.StatusCode == HttpStatusCode.Forbidden, $"viewer {method} {path}: {(int)asViewer.StatusCode}");
            Assert.Equal("integration", asAdmin.Headers.GetValues("X-Upstream-Service").Single());
            Assert.True(asAdmin.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict,
                $"admin {method} {path}: {(int)asAdmin.StatusCode}");
            // A problem from the handler, not "no such endpoint" (an empty 404).
            Assert.Equal("application/problem+json", asAdmin.Content.Headers.ContentType?.MediaType);
        }
    }

    [IntegrationLiveFact]
    public async Task Without_a_token_the_gateway_refuses_and_without_a_permission_the_service_does()
    {
        using var anonymous = await SendAsync(HttpMethod.Get, "/api/integration/overview", permissions: null);
        using var nobody = await SendAsync(HttpMethod.Get, "/api/integration/overview", permissions: "Sales.Customers.View");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, nobody.StatusCode);
    }

    [IntegrationLiveFact]
    public async Task One_public_OpenAPI_document_has_every_route_and_types_every_answer()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/integration/openapi/v1.json", permissions: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.EndsWith("/api", document.GetProperty("servers")[0].GetProperty("url").GetString()!.TrimEnd('/'), StringComparison.Ordinal);
        var paths = document.GetProperty("paths");
        var operations = paths.EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject().Select(o => (Path: p.Name, Method: o.Name.ToUpperInvariant(), Operation: o.Value)))
            .Where(o => o.Path.StartsWith("/integration/", StringComparison.Ordinal))
            .ToList();
        // 15 GETs and 16 changes (Changes): every route of the §11 v1 table.
        Assert.Equal(31, operations.Count);
        foreach (var (path, method, operation) in operations)
        {
            Assert.True(operation.TryGetProperty("operationId", out _), $"{method} {path} has no operationId (orval names the hook after it)");
            var success = operation.GetProperty("responses").EnumerateObject().Where(r => r.Name.StartsWith('2')).ToList();
            Assert.True(success.Count > 0, $"{method} {path} documents no success answer");
            foreach (var answer in success.Where(r => r.Name != "204"))
            {
                Assert.True(answer.Value.TryGetProperty("content", out var content)
                    && content.TryGetProperty("application/json", out var json) && json.TryGetProperty("schema", out _),
                    $"{method} {path} {answer.Name} has no JSON schema");
            }
        }

        var schemas = document.GetProperty("components").GetProperty("schemas");
        foreach (var dto in new[] { "OverviewDto", "ConnectionOverviewDto", "CallerDto", "PartnerDto", "BindingDto", "AsyncRequestDto", "InboundMessageDto" })
        {
            Assert.True(schemas.TryGetProperty(dto, out var schema), $"{dto} is not in the document");
            var required = schema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()).ToList() : [];
            if (schema.GetProperty("properties").TryGetProperty("actions", out _))
            {
                Assert.Contains("actions", required);
            }
        }

        // Strict numbers: counts are integers, never "integer or string".
        var calls = schemas.GetProperty("ConnectionOverviewDto").GetProperty("properties").GetProperty("calls24h");
        Assert.Equal("integer", calls.GetProperty("type").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? permissions, string? body = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (permissions is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "signed-in");
            request.Headers.Add(IntegrationApiFactory.PermissionsHeader, permissions);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            request.Content = body is null ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        var response = await _gateway!.GetTestClient().SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private static IEnumerable<JsonElement> ActionLists(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name == "actions" && property.Value.ValueKind == JsonValueKind.Array)
                {
                    yield return property.Value;
                }

                foreach (var nested in ActionLists(property.Value))
                {
                    yield return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var nested in element.EnumerateArray().SelectMany(ActionLists))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// Web.Bff's integration routes and cluster, exactly as its appsettings.json has them, in front of
    /// <paramref name="api"/>. A request with a bearer token is signed in (the real token check is BffAuth's).
    /// </summary>
    private static async Task<WebApplication> StartGatewayAsync(IntegrationApiFactory api)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddJsonStream(new MemoryStream(BffIntegrationProxySection()));
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, SignedIn>("test", null);
        builder.Services.AddAuthorization();
        builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
        builder.Services.RemoveAll<IForwarderHttpClientFactory>();
        builder.Services.AddSingleton<IForwarderHttpClientFactory>(new ToTestServer(api));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapReverseProxy();
        await app.StartAsync();
        return app;
    }

    /// <summary>{"ReverseProxy": {Routes: the integration routes, Clusters: integration}} from Web.Bff's appsettings.json.</summary>
    private static byte[] BffIntegrationProxySection()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BFF", "Web.Bff", "appsettings.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        using var bff = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "BFF", "Web.Bff", "appsettings.json")));
        var proxy = bff.RootElement.GetProperty("ReverseProxy");
        var routes = proxy.GetProperty("Routes").EnumerateObject()
            .Where(r => r.Value.GetProperty("ClusterId").GetString() == "integration")
            .ToDictionary(r => r.Name, r => r.Value.Clone());
        Assert.Equal(3, routes.Count);
        var clusters = new Dictionary<string, JsonElement> { ["integration"] = proxy.GetProperty("Clusters").GetProperty("integration").Clone() };
        return JsonSerializer.SerializeToUtf8Bytes(new { ReverseProxy = new { Routes = routes, Clusters = clusters } });
    }

    private sealed class ToTestServer(IntegrationApiFactory api) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(api.Server.CreateHandler(), disposeHandler: false);
    }

    private sealed class SignedIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers.Authorization.Count > 0
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user")], Scheme.Name)), Scheme.Name))
                : AuthenticateResult.NoResult());
    }
}
