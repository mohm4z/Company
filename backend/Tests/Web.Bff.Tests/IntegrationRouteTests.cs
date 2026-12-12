using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using BB.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Web.Bff.RateLimiting;
using Web.Bff.Routes;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/INTEGRATION-PLAN.md §12, phase I7: Web.Bff's real route table (its appsettings.json "ReverseProxy" section, only the
/// integration cluster's address moved to a local service) sends <c>/api/integration/...</c> to Integration.Api's
/// <c>/integration/...</c> with a token, the OpenAPI document and Swagger UI without one, and nothing that looks like a
/// gRPC path. The service behind it is a real Kestrel app with the services' own API docs setup (BB.Web), so the
/// document's server URL is checked as the frontend's orval generator reads it.
/// </summary>
public sealed class IntegrationRouteTests : IAsyncLifetime
{
    private const string Token = "Bearer signed-in";

    private readonly ConcurrentQueue<(string Path, string Query, string? Prefix, string? Authorization)> _seen = new();
    private WebApplication _service = null!;
    private WebApplication _gateway = null!;

    public async Task InitializeAsync()
    {
        _service = await StartServiceAsync();
        var address = _service.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _gateway = await StartGatewayAsync(address);
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _service.DisposeAsync();
    }

    [Fact]
    public async Task A_management_call_reaches_the_service_without_the_api_prefix_and_with_the_token()
    {
        var response = await Send(HttpMethod.Get, "/api/integration/connections?pageSize=5", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("integration", response.Headers.GetValues("X-Upstream-Service").Single());
        Assert.Equal("Web.Bff", response.Headers.GetValues("X-Gateway").Single());
        var seen = Assert.Single(_seen);
        Assert.Equal("/integration/connections", seen.Path);
        Assert.Equal("?pageSize=5", seen.Query);
        Assert.Equal("/api", seen.Prefix);
        Assert.Equal(Token, seen.Authorization);
    }

    [Theory]
    [InlineData("/api/integration/overview")]
    [InlineData("/api/integration/callers")]
    [InlineData("/api/integration/partners/acme")]
    public async Task A_management_call_without_a_token_is_refused_by_the_gateway(string path)
    {
        var response = await Send(HttpMethod.Get, path, authorization: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_seen);
    }

    [Fact]
    public async Task The_OpenAPI_document_is_public_and_its_server_url_plus_its_paths_is_the_gateway_route()
    {
        var response = await Send(HttpMethod.Get, "/api/integration/openapi/v1.json", authorization: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/openapi/v1.json", Assert.Single(_seen).Path);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        var server = new Uri(document.GetProperty("servers")[0].GetProperty("url").GetString()!);
        Assert.Equal("/api", server.AbsolutePath.TrimEnd('/'));
        Assert.True(document.GetProperty("paths").TryGetProperty("/integration/overview", out _));
    }

    [Fact]
    public async Task Swagger_UI_is_public_through_the_gateway()
    {
        var response = await Send(HttpMethod.Get, "/api/integration/swagger/index.html", authorization: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/swagger/index.html", Assert.Single(_seen).Path);
    }

    [Theory]
    [InlineData("/integration.v1.PartyVerification/Verify")]
    [InlineData("/sales.internal.v1.SalesInternal/GetCustomerStatusByTaxNumber")]
    [InlineData("/api/integration.v1.PartyVerification/Verify")]
    public async Task A_gRPC_path_matches_no_route(string path)
    {
        var response = await Send(HttpMethod.Post, path, Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_seen);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? authorization)
    {
        using var request = new HttpRequestMessage(method, path);
        if (authorization is not null)
        {
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
        }

        var response = await _gateway.GetTestClient().SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    /// <summary>Integration.Api's shape: routes under <c>/integration</c>, BB.Web's API docs and forwarded headers.</summary>
    private async Task<WebApplication> StartServiceAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddServiceApiDocs("Integration", "Test");
        var app = builder.Build();
        app.UseGatewayForwardedHeaders();
        app.Use(async (context, next) =>
        {
            _seen.Enqueue((
                context.Request.Path.Value!,
                context.Request.QueryString.Value ?? string.Empty,
                context.Request.PathBase.HasValue ? context.Request.PathBase.Value : null,
                context.Request.Headers.Authorization.FirstOrDefault()));
            await next(context);
        });
        app.MapServiceApiDocs("Integration");
        app.MapGet("/integration/connections", () => TypedResults.Ok(Array.Empty<string>()));
        app.MapGet("/integration/overview", () => TypedResults.Ok(new { connections = Array.Empty<string>() }));
        await app.StartAsync();
        return app;
    }

    /// <summary>
    /// Web.Bff's proxy with its real "ReverseProxy" section. A request with <see cref="Token"/> is signed in (the real
    /// token validation is BffAuth's business); YARP's "default" policy needs that, "anonymous" does not.
    /// </summary>
    private static async Task<WebApplication> StartGatewayAsync(string serviceAddress)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.Configuration
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReverseProxy:Clusters:integration:Destinations:primary:Address"] = serviceAddress,
                // The identity routes name the sign-in limits; without Redis each host counts on its own.
                ["Redis:Cache:ConnectionString"] = "127.0.0.1:1",
                ["Redis:Coordination:ConnectionString"] = "127.0.0.1:1",
            });
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, SignedIn>("test", null);
        builder.Services.AddAuthorization();
        builder.Services.AddProblemDetails();
        builder.Services.AddAuthRateLimiting(builder.Configuration);
        builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapGatewayProxy();
        await app.StartAsync();
        return app;
    }

    private sealed class SignedIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers.Authorization.ToString() == Token
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user-1")], Scheme.Name)), Scheme.Name))
                : AuthenticateResult.NoResult());
    }
}
