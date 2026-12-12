using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using BB.Observability;
using BB.Observability.Tests.Support;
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
using Platform.Authorization.Client.Enforcement;
using Web.Bff.Jobs;
using Web.Bff.RateLimiting;
using Web.Bff.Routes;

namespace Web.Bff.Tests.Support;

/// <summary>What a <see cref="FakeWorker"/> received.</summary>
internal sealed record SeenRequest(
    string Method, string Path, string PathBase, string? Authorization, string? ForwardedPrefix, string? IdempotencyKey);

/// <summary>
/// A job worker behind the gateway: a real Kestrel app on a free loopback port with the workers' forwarded-header
/// handling (<see cref="ApiDocumentationExtensions.UseGatewayForwardedHeaders"/>) and OpenAPI document, so links built
/// from <c>PathBase</c> look as they do behind Web.Bff. <c>/jobs/{service}/summary</c> answers per service with
/// <see cref="Summaries"/> (default: a 200 summary); any other path echoes what arrived.
/// </summary>
internal sealed class FakeWorker : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeWorker(WebApplication app, ConcurrentQueue<SeenRequest> seen, ConcurrentDictionary<string, Func<HttpContext, Task<IResult>>> summaries)
    {
        _app = app;
        _seen = seen;
        Summaries = summaries;
        Address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/";
    }

    private readonly ConcurrentQueue<SeenRequest> _seen;

    /// <summary>The worker's base address, ending with <c>/</c> (a cluster destination).</summary>
    public string Address { get; }

    public IReadOnlyList<SeenRequest> Seen => [.. _seen];

    /// <summary>The answer of <c>GET /jobs/{service}/summary</c> by service; missing = a 200 summary.</summary>
    public ConcurrentDictionary<string, Func<HttpContext, Task<IResult>>> Summaries { get; }

    public static object Summary(string service, int running = 1) => new
    {
        service,
        running,
        queued = 2,
        scheduled = 3,
        failed = 4,
        succeededLast24Hours = 50,
        failedLast24Hours = 6,
        servers = 2,
        observedAtUtc = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc),
    };

    public static async Task<FakeWorker> StartAsync()
    {
        var seen = new ConcurrentQueue<SeenRequest>();
        var summaries = new ConcurrentDictionary<string, Func<HttpContext, Task<IResult>>>(StringComparer.Ordinal);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddServiceApiDocs("Sales jobs", "Fake worker");
        var app = builder.Build();
        // The prefix header as sent (UseForwardedHeaders removes it once it is applied to PathBase).
        app.Use((context, next) =>
        {
            context.Items["prefix"] = context.Request.Headers["X-Forwarded-Prefix"].FirstOrDefault();
            return next(context);
        });
        app.UseGatewayForwardedHeaders();
        app.Use(async (context, next) =>
        {
            var headers = context.Request.Headers;
            seen.Enqueue(new SeenRequest(
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                context.Request.PathBase.Value ?? string.Empty,
                headers.Authorization.Count > 0 ? headers.Authorization.ToString() : null,
                context.Items["prefix"] as string,
                headers.TryGetValue("Idempotency-Key", out var key) ? key.ToString() : null));
            await next(context);
        });
        app.MapOpenApi();
        app.MapGet("/jobs/{service}/summary", (string service, HttpContext context) =>
            summaries.TryGetValue(service, out var answer) ? answer(context) : Task.FromResult(Results.Ok(Summary(service))));
        // Run now as J5 answers it: 202 with a statusUrl built from the request's PathBase.
        app.MapPost("/jobs/{service}/definitions/{id}/runs", (string service, HttpContext context) =>
        {
            var statusUrl = $"{context.Request.PathBase}/jobs/{service}/runs/61";
            return Results.Accepted(statusUrl, new { runId = 61, statusUrl });
        });
        app.Map("/{**rest}", (HttpContext context) =>
            Results.Ok(new { path = context.Request.Path.Value, query = context.Request.QueryString.Value }));
        await app.StartAsync();
        return new FakeWorker(app, seen, summaries);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>An address nobody listens on: connections are refused.</summary>
    public static string ClosedAddress()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}/";
    }
}

/// <summary>
/// Web.Bff for the jobs tests: YARP from configuration with the gateway's proxy pipeline, the jobs overview, a test
/// scheme in place of the access token and the permission copy in <see cref="HeaderPermissions"/>; the order of
/// Program.cs. <paramref name="useBffSettings"/> starts from Web.Bff's own appsettings(.Development).json (copied next
/// to the tests); otherwise only <paramref name="settings"/> count. The gateway's clock is <paramref name="time"/>, by
/// default a <see cref="ManualClock"/> nobody moves: the overview's per-worker timeout never fires on its own, however
/// slow the machine, and a test that needs it moves the clock.
/// </summary>
internal static class JobsGateway
{
    public static async Task<WebApplication> StartAsync(
        CapturingSink sink,
        IReadOnlyDictionary<string, string?> settings,
        bool useBffSettings,
        HeaderPermissions? permissions = null,
        ManualClock? time = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development",
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.UseTestServer();
        if (!useBffSettings)
        {
            builder.Configuration.Sources.Clear();
        }

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:Elasticsearch:Enabled"] = "false",
        });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddPlatformObservability("web-bff", logger => logger.WriteTo.Sink(sink));
        builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
        builder.Services.AddAuthentication(TestUser.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestUser>(TestUser.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IPermissionChecker>(permissions ?? new HeaderPermissions());
        builder.Services.AddSingleton<TimeProvider>(time ?? new ManualClock());
        builder.Services.AddJobsOverview(builder.Configuration);
        // Web.Bff's own routes name the sign-in limit (identity-account); the limits themselves are tested elsewhere.
        builder.Services.AddRateLimiter(options =>
            options.AddPolicy(AuthRateLimiting.SignInPolicy, _ => RateLimitPartition.GetNoLimiter("test")));

        var app = builder.Build();
        app.UsePlatformObservability();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapJobsOverviewEndpoints();
        app.MapGatewayProxy();
        await app.StartAsync();
        return app;
    }
}

/// <summary>
/// Stands in for the access token: a user when <c>Authorization: Bearer &lt;token&gt;</c> is sent, with the permissions
/// of <see cref="PermissionsHeader"/> (comma separated) as <c>perm</c> claims for <see cref="HeaderPermissions"/>.
/// </summary>
internal sealed class TestUser(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string PermissionsHeader = "X-Test-Permissions";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("sub", "3f2a0c1e-7d4b-4a59-9f0e-1c2d3e4f5a6b") };
        claims.AddRange(Request.Headers[PermissionsHeader].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(permission => new Claim("perm", permission)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}

/// <summary>The gateway's permission copy for tests: the user's <c>perm</c> claims.</summary>
internal sealed class HeaderPermissions : IPermissionChecker
{
    public bool IsReady { get; set; } = true;

    public bool HasAny(ClaimsPrincipal user, IEnumerable<string> permissions) =>
        permissions.Any(GetPermissions(user).Contains);

    public IReadOnlySet<string> GetPermissions(ClaimsPrincipal user) =>
        user.FindAll("perm").Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal);
}
