using System.Net;
using BB.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Web.Bff.Ingress;
using Web.Bff.RateLimiting;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md phase C6: behind the ingress the connection comes from the proxy. Web.Bff applies
/// <c>X-Forwarded-*</c> only from loopback and the networks of the <c>ForwardedHeaders</c> section, so the per-IP sign-in
/// limits count browsers, not the ingress; the services behind Web.Bff (BB.Web) do the same for Web.Bff's headers, so
/// Identity builds its sign-in redirect for the browser's origin. TestServer requests set the connection's address.
/// </summary>
public sealed class ForwardedHeadersTests
{
    private const string PodNetwork = "172.16.0.0/12";
    private static readonly IPAddress Ingress = IPAddress.Parse("172.28.0.5");
    private static readonly IPAddress Outsider = IPAddress.Parse("203.0.113.9");

    [Fact]
    public async Task Behind_a_trusted_ingress_each_browser_has_its_own_sign_in_bucket()
    {
        await using var gateway = await StartGatewayAsync(PodNetwork);

        // Alice uses up her two attempts; Bob, behind the same ingress, still has his.
        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, Ingress, "198.51.100.10")).Status);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, Ingress, "198.51.100.10")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(gateway, Ingress, "198.51.100.10")).Status);

        var bob = await SignIn(gateway, Ingress, "198.51.100.20");
        Assert.Equal(HttpStatusCode.OK, bob.Status);
        Assert.Equal("198.51.100.20 http://localhost:5180", bob.Body);
    }

    [Fact]
    public async Task Without_the_ingress_network_configured_every_browser_shares_the_ingress_bucket()
    {
        // The behaviour before C6 (only loopback trusted): what the setting fixes.
        await using var gateway = await StartGatewayAsync(knownNetwork: null);

        var alice = await SignIn(gateway, Ingress, "198.51.100.10");
        Assert.Equal("172.28.0.5 http://web-bff:8080", alice.Body);
        await SignIn(gateway, Ingress, "198.51.100.11");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(gateway, Ingress, "198.51.100.20")).Status);
    }

    [Fact]
    public async Task A_client_outside_the_trusted_networks_cannot_choose_its_address()
    {
        await using var gateway = await StartGatewayAsync(PodNetwork);

        var first = await SignIn(gateway, Outsider, "198.51.100.10");
        Assert.Equal("203.0.113.9 http://web-bff:8080", first.Body);
        await SignIn(gateway, Outsider, "198.51.100.11");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(gateway, Outsider, "198.51.100.12")).Status);
    }

    [Fact]
    public async Task Only_the_entry_added_by_the_ingress_counts_not_one_the_browser_sent()
    {
        await using var gateway = await StartGatewayAsync(PodNetwork);

        // The browser sent "X-Forwarded-For: 192.0.2.1"; nginx appended the address it saw.
        var response = await SignIn(gateway, Ingress, "192.0.2.1, 198.51.100.10");

        Assert.Equal("198.51.100.10 http://localhost:5180", response.Body);
    }

    [Fact]
    public async Task An_invalid_network_stops_the_start()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var gateway = await StartGatewayAsync("172.16.0.0/40");
        });

        Assert.Contains("ForwardedHeaders:KnownNetworks", error.Message);
    }

    [Theory]
    [InlineData(PodNetwork, "http://localhost:5180/identity/connect/authorize?client_id=web-bff")]
    [InlineData(null, "http://identity-api:8080/connect/authorize?client_id=web-bff")]
    public async Task A_service_behind_Web_Bff_sees_the_browser_origin_only_when_the_gateway_network_is_trusted(
        string? knownNetwork, string expectedUrl)
    {
        // What Identity's authorization endpoint does with the request URL: the sign-in page's returnUrl. Without the
        // gateway's network trusted, the browser was sent to the container address after signing in.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        if (knownNetwork is not null)
        {
            builder.Configuration["ForwardedHeaders:KnownNetworks:0"] = knownNetwork;
        }

        builder.Services.AddServiceApiDocs("Test", "Test service");
        await using var service = builder.Build();
        service.UseGatewayForwardedHeaders();
        service.MapGet("/connect/authorize", (HttpContext http) => http.Request.GetEncodedUrl());
        await service.StartAsync();

        var context = await service.GetTestServer().SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse("172.28.0.11"); // a Web.Bff pod
            http.Request.Method = HttpMethods.Get;
            http.Request.Host = new HostString("identity-api:8080");
            http.Request.Path = "/connect/authorize";
            http.Request.QueryString = new QueryString("?client_id=web-bff");
            http.Request.Headers["X-Forwarded-For"] = "198.51.100.10";
            http.Request.Headers["X-Forwarded-Proto"] = "http";
            http.Request.Headers["X-Forwarded-Host"] = "localhost:5180";
            http.Request.Headers["X-Forwarded-Prefix"] = "/identity";
        });

        Assert.Equal(expectedUrl, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    private static async Task<(HttpStatusCode Status, string Body)> SignIn(WebApplication gateway, IPAddress from, string forwardedFor)
    {
        var context = await gateway.GetTestServer().SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = from;
            http.Request.Method = HttpMethods.Post;
            http.Request.Host = new HostString("web-bff:8080");
            http.Request.Path = "/identity/account/login";
            http.Request.Headers["X-Forwarded-For"] = forwardedFor;
            http.Request.Headers["X-Forwarded-Proto"] = "http";
            http.Request.Headers["X-Forwarded-Host"] = "localhost:5180";
        });

        return ((HttpStatusCode)context.Response.StatusCode, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    /// <summary>
    /// Web.Bff's registration and pipeline order (Program.cs) for the forwarded headers and the rate limits. The window
    /// lasts an hour and the clock never moves, so no pause on a busy machine refills a bucket or lets the rate limiter
    /// drop it as idle (10 s, on this clock) between two requests.
    /// </summary>
    private static async Task<WebApplication> StartGatewayAsync(string? knownNetwork)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration["RateLimiting:SignIn:PermitLimit"] = "2";
        builder.Configuration["RateLimiting:SignIn:Window"] = "01:00:00";
        // No Redis: each host counts on its own (the shared counters: SharedStateTests).
        builder.Configuration["Redis:Cache:ConnectionString"] = "127.0.0.1:1";
        builder.Configuration["Redis:Coordination:ConnectionString"] = "127.0.0.1:1";
        if (knownNetwork is not null)
        {
            builder.Configuration["ForwardedHeaders:KnownNetworks:0"] = knownNetwork;
        }

        builder.Services.AddSingleton<TimeProvider>(new ManualClock());
        builder.Services.AddAuthRateLimiting(builder.Configuration);
        builder.Services.AddIngressForwardedHeaders();

        var app = builder.Build();
        app.UseIngressForwardedHeaders();
        app.UseRateLimiter();
        app.MapPost("/identity/account/login", (HttpContext http) =>
                $"{http.Connection.RemoteIpAddress} {http.Request.Scheme}://{http.Request.Host}")
            .RequireRateLimiting(AuthRateLimiting.SignInPolicy);

        try
        {
            await app.StartAsync();
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }
}
