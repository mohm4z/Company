using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using BB.Infrastructure.Idempotency;
using BB.Jobs.Definitions;
using BB.Jobs.History;
using BB.Jobs.Management;
using BB.Messaging.Outbox;
using BB.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Audit.Client;
using Platform.Authorization.Client.Enforcement;
using Xunit.Abstractions;

namespace BB.Jobs.Tests.Support;

/// <summary>
/// A worker of the test service <c>test</c> with its management API, on Oracle (own table prefix), served by a test
/// server: the real endpoints, idempotency store, audit recorder and permission requirement; a test sign-in scheme
/// (<c>Authorization: Test &lt;user id&gt;</c>) and permissions set per user by the test (<see cref="Grant"/>).
/// </summary>
public sealed class JobsApiTestHost : IAsyncDisposable
{
    public const string ViewPermission = "Test.Jobs.View";
    public const string ManagePermission = "Test.Jobs.Manage";

    private readonly ITestOutputHelper? _output;

    private JobsApiTestHost(WebApplication app, string prefix, CapturingLoggerProvider logs, ITestOutputHelper? output)
    {
        App = app;
        Prefix = prefix;
        Logs = logs;
        _output = output;
    }

    public WebApplication App { get; }

    public string Prefix { get; }

    public CapturingLoggerProvider Logs { get; }

    /// <summary>A client of the test server (after start).</summary>
    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => App.Services;

    public JobRecorder Recorder => Services.GetRequiredService<JobRecorder>();

    /// <param name="services">Changes to the worker's services after its own registrations (test doubles).</param>
    public static async Task<JobsApiTestHost> CreateAsync(
        Action<JobsBuilder> configure, ITestOutputHelper? output = null, Dictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
    {
        var prefix = OracleJobsDatabase.NewPrefix();
        var logs = new CapturingLoggerProvider();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddProvider(logs);
        var values = JobsTestHost.Settings();
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        JobsTestHost.AddTestWorker(builder, prefix, configure);

        // What a worker's host adds around the API (Sales.Worker: observability, BB.Security, Platform.Authorization.Client,
        // persistence), with a test sign-in and test permissions instead of tokens and the Kafka snapshot.
        builder.Services.AddProblemDetails();
        builder.Services.AddIdempotencyStore<TestJobsDbContext>(builder.Configuration);
        builder.Services.AddPlatformAudit(builder.Configuration, serviceName: "Test");
        builder.Services.AddCurrentUser();
        builder.Services.AddAuthentication(TestAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>(TestAuthentication.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<TestPermissions>();
        builder.Services.AddSingleton<IPermissionChecker>(sp => sp.GetRequiredService<TestPermissions>());
        builder.Services.AddSingleton<IAuthorizationHandler, TestPermissionHandler>();
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapJobManagementEndpoints(JobsTestHost.ServiceName, ViewPermission, ManagePermission);
        app.VerifyEveryEndpointRequiresAPermission();

        var host = new JobsApiTestHost(app, prefix, logs, output);
        try
        {
            await JobsTestHost.MigrateAsync(app.Services);
            await app.StartAsync();
            host.Client = app.GetTestClient();
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        return host;
    }

    /// <summary>Gives <paramref name="userId"/> exactly these permissions.</summary>
    public void Grant(Guid userId, params string[] permissions) => Services.GetRequiredService<TestPermissions>().Set(userId, permissions);

    /// <summary>A request signed in as <paramref name="userId"/> (null: no token).</summary>
    public static HttpRequestMessage Request(HttpMethod method, string url, Guid? userId, HttpContent? content = null, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        if (userId is { } id)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(TestAuthentication.SchemeName, id.ToString());
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return request;
    }

    public async Task<T> WithDbAsync<T>(Func<TestJobsDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TestJobsDbContext>());
    }

    public Task<JobRun?> RunAsync(string runId) =>
        WithDbAsync(db => db.Set<JobRun>().AsNoTracking().SingleOrDefaultAsync(r => r.RunId == runId));

    /// <summary>The audit entries written to the outbox so far (payload JSON), oldest first.</summary>
    public Task<List<string>> AuditPayloadsAsync() =>
        WithDbAsync(db => db.Set<OutboxMessage>().AsNoTracking().Where(m => m.Topic == Audit.Contracts.Topics.Entries)
            .OrderBy(m => m.Id).Select(m => m.Payload).ToListAsync());

    public async Task<JobRun> WaitForRunAsync(string runId, JobRunState state, TimeSpan? timeout = null)
    {
        JobRun? run = null;
        await Eventually.WaitAsync(
            async () => (run = await RunAsync(runId))?.State == state,
            timeout,
            () => $"run {runId} to be {state} (it is {run?.State.ToString() ?? "not recorded"})");
        return run!;
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await App.StopAsync(stop.Token);
        }
        catch (InvalidOperationException)
        {
            // Never started.
        }
        finally
        {
            await App.DisposeAsync();
            HangfireLogs.Reset();
            OracleJobsDatabase.Drop(Prefix);
            if (_output is not null)
            {
                foreach (var entry in Logs.Entries.Where(e => e.Level >= LogLevel.Information && !e.Category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)))
                {
                    _output.WriteLine($"{entry.Level,-11} {entry.Category}: {entry.Message}{(entry.Exception is null ? string.Empty : " | " + entry.Exception.GetType().Name + ": " + entry.Exception.Message)}");
                }
            }
        }
    }
}

/// <summary><c>Authorization: Test &lt;user id&gt;</c> signs in as that user (claim <c>sub</c>); no header: anonymous.</summary>
public sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(SchemeName + " ", StringComparison.Ordinal))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim(TokenClaimTypes.Subject, header[(SchemeName.Length + 1)..]), new Claim(TokenClaimTypes.Name, "Test operator")], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

/// <summary>Permissions per user, set by the test; fail closed like the real checker.</summary>
public sealed class TestPermissions : IPermissionChecker
{
    private readonly ConcurrentDictionary<Guid, IReadOnlySet<string>> _users = new();

    public bool IsReady => true;

    public void Set(Guid userId, IEnumerable<string> permissions) => _users[userId] = permissions.ToHashSet(StringComparer.Ordinal);

    public bool HasAny(ClaimsPrincipal user, IEnumerable<string> permissions)
    {
        var granted = GetPermissions(user);
        return permissions.Any(granted.Contains);
    }

    public IReadOnlySet<string> GetPermissions(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(TokenClaimTypes.Subject)?.Value, out var id) && _users.TryGetValue(id, out var granted)
            ? granted
            : new HashSet<string>();
}

/// <summary>The platform's permission requirement, checked against <see cref="TestPermissions"/>.</summary>
public sealed class TestPermissionHandler(IPermissionChecker checker) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (checker.HasAny(context.User, requirement.Permissions))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
