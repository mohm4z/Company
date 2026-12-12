using System.Net;
using System.Text;
using BB.Domain.Errors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Web.Bff.Auth;
using Web.Bff.Ingress;
using Web.Bff.RateLimiting;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// Round-2 A-07: a whole office behind one NAT shares one IP address. Password posts are counted per account (with a
/// larger per-IP ceiling), refreshes per session, and Web.Bff will not start outside Development with no trusted proxy.
/// </summary>
public sealed class RateLimitPartitionTests
{
    private static readonly IPAddress Office = IPAddress.Parse("198.51.100.7");

    [Fact]
    public async Task Password_posts_are_counted_per_account_not_per_address()
    {
        await using var gateway = await StartGatewayAsync();

        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, "alice")).Status);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, "Alice ")).Status);
        var limited = await SignIn(gateway, "ALICE");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
        Assert.Contains(PlatformErrorCodes.RateLimit.Exceeded.Code, limited.Body, StringComparison.Ordinal);

        // Bob, same office address, still has his attempts; and the body reaches Identity unchanged.
        var bob = await SignIn(gateway, "bob");
        Assert.Equal(HttpStatusCode.OK, bob.Status);
        Assert.Equal("{\"userName\":\"bob\",\"password\":\"x\"}", bob.Body);
    }

    [Fact]
    public async Task One_address_has_a_ceiling_whatever_the_accounts()
    {
        await using var gateway = await StartGatewayAsync();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, $"user{i}")).Status);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(gateway, "user99")).Status);
    }

    [Fact]
    public async Task A_post_without_a_user_name_counts_per_address()
    {
        await using var gateway = await StartGatewayAsync();

        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, userName: null)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, userName: null)).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(gateway, userName: null)).Status);
    }

    [Fact]
    public async Task Refreshes_are_counted_per_session()
    {
        await using var gateway = await StartGatewayAsync();
        var cookies = gateway.Services.GetRequiredService<AuthCookies>();
        var first = RefreshCookie(cookies, "refresh-token-1");
        var second = RefreshCookie(cookies, "refresh-token-2");

        Assert.Equal(HttpStatusCode.OK, await Refresh(gateway, first));
        Assert.Equal(HttpStatusCode.OK, await Refresh(gateway, first));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Refresh(gateway, first));

        // Another session from the same address is not affected.
        Assert.Equal(HttpStatusCode.OK, await Refresh(gateway, second));
    }

    [Fact]
    public async Task Outside_development_web_bff_does_not_start_without_a_trusted_proxy()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => StartGatewayAsync("Production"));

        var validation = Assert.IsType<OptionsValidationException>(error is AggregateException aggregate ? aggregate.InnerExceptions.Single() : error);
        Assert.Contains("KnownNetworks", validation.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outside_development_web_bff_starts_with_a_trusted_network()
    {
        await using var gateway = await StartGatewayAsync("Production", knownNetwork: "10.0.0.0/8");

        Assert.Equal(HttpStatusCode.OK, (await SignIn(gateway, "alice")).Status);
    }

    private static async Task<(HttpStatusCode Status, string Body)> SignIn(WebApplication gateway, string? userName)
    {
        var body = userName is null ? "{\"password\":\"x\"}" : $"{{\"userName\":\"{userName}\",\"password\":\"x\"}}";
        var context = await gateway.GetTestServer().SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = Office;
            http.Request.Method = HttpMethods.Post;
            http.Request.Path = "/identity/account/login";
            http.Request.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(body);
            http.Request.ContentLength = bytes.Length;
            http.Request.Body = new MemoryStream(bytes);
        });

        return ((HttpStatusCode)context.Response.StatusCode, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    private static async Task<HttpStatusCode> Refresh(WebApplication gateway, string cookie)
    {
        var context = await gateway.GetTestServer().SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = Office;
            http.Request.Method = HttpMethods.Post;
            http.Request.Path = "/bff/auth/refresh";
            http.Request.Headers.Cookie = cookie;
        });
        return (HttpStatusCode)context.Response.StatusCode;
    }

    /// <summary>The <c>company.refresh</c> cookie as Web.Bff would have set it.</summary>
    private static string RefreshCookie(AuthCookies cookies, string token)
    {
        var http = new DefaultHttpContext();
        cookies.SetRefreshToken(http.Response, token);
        var setCookie = http.Response.Headers.SetCookie.ToString();
        return setCookie[..setCookie.IndexOf(';', StringComparison.Ordinal)];
    }

    /// <summary>
    /// Web.Bff's registration and pipeline order (Program.cs) for the account reader and the rate limits. Every window
    /// lasts an hour and the clock never moves: the rate limiter drops a partition idle for 10 s (its limiter's
    /// <c>IdleDuration</c>, on this clock) and a window refills when it ends, so on a busy machine a pause between two
    /// requests would otherwise start the count again.
    /// </summary>
    private static async Task<WebApplication> StartGatewayAsync(string environment = "Development", string? knownNetwork = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["RateLimiting:SignIn:PermitLimit"] = "2";
        builder.Configuration["RateLimiting:SignIn:Window"] = "01:00:00";
        builder.Configuration["RateLimiting:SignInPerIp:PermitLimit"] = "5";
        builder.Configuration["RateLimiting:SignInPerIp:Window"] = "01:00:00";
        builder.Configuration["RateLimiting:Refresh:PermitLimit"] = "2";
        builder.Configuration["RateLimiting:Refresh:Window"] = "01:00:00";
        // No Redis: each host counts on its own (the shared counters: SharedStateTests).
        builder.Configuration["Redis:Cache:ConnectionString"] = "127.0.0.1:1,password=test";
        builder.Configuration["Redis:Coordination:ConnectionString"] = "127.0.0.1:1,password=test";
        builder.Configuration["Redis:Environment"] = "test";
        if (knownNetwork is not null)
        {
            builder.Configuration["ForwardedHeaders:KnownNetworks:0"] = knownNetwork;
        }

        builder.Services.AddSingleton<TimeProvider>(new ManualClock());
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddOptions<BffAuthOptions>();
        builder.Services.AddSingleton<AuthCookies>();
        builder.Services.AddAuthRateLimiting(builder.Configuration);
        builder.Services.AddIngressForwardedHeaders();

        var app = builder.Build();
        app.UseIngressForwardedHeaders();
        app.UseMiddleware<SignInAccountReader>();
        app.UseRateLimiter();
        // An explicit Task<string>: a bare async (HttpContext) lambda would bind as a RequestDelegate and drop the result.
        app.MapPost("/identity/account/login", async Task<string> (HttpContext http) => await new StreamReader(http.Request.Body).ReadToEndAsync())
            .RequireRateLimiting(AuthRateLimiting.SignInPolicy);
        app.MapPost("/bff/auth/refresh", () => "refreshed").RequireRateLimiting(AuthRateLimiting.RefreshPolicy);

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
