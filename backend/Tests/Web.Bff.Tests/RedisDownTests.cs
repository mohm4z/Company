using System.Net;
using Serilog.Events;
using Testcontainers.Redis;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §8 / §9: the Coordination Redis goes down while two Web.Bff pods run. A refresh answers
/// 503 and keeps the cookie (Identity is not called), the rate limits fall back to each pod's own windows (logged once),
/// and the key ring already loaded keeps the cookies readable. Its own Valkey container, stopped by the test.
/// </summary>
public sealed class RedisDownTests : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder(RedisContainerFixture.Image).Build();
    private readonly FakeIdentity _identity = new();
    private BffHost _a = null!;
    private BffHost _b = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var settings = new Dictionary<string, string?> { ["RateLimiting:SignInFlowPerIp:PermitLimit"] = "3" };
        _a = await BffHost.StartAsync(_container.GetConnectionString(), "down", _identity, settings: settings);
        await _a.StartSignInAsync();
        _b = await BffHost.StartAsync(_container.GetConnectionString(), "down", _identity, settings: settings);
    }

    public async Task DisposeAsync()
    {
        await _a.DisposeAsync();
        await _b.DisposeAsync();
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task Refresh_answers_503_and_rate_limits_fall_back_to_each_pod()
    {
        var (signIn, state) = await _b.StartSignInAsync();
        var (cookie, _) = await _a.CompleteSignInAsync(signIn, state);

        await _container.StopAsync();
        await Task.Delay(500);

        foreach (var host in new[] { _a, _b })
        {
            using var refresh = await host.RefreshAsync(cookie);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refresh.StatusCode);
            // The cookie stays: the session is not over, only unreachable for now.
            Assert.Null(Cookies.Get(refresh, "company.refresh"));
        }

        Assert.Equal(0, _identity.RefreshCalls);

        // Each pod counts on its own now: 3 sign-in starts per pod (the key ring loaded earlier still protects the cookie).
        foreach (var host in new[] { _a, _b })
        {
            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 4; i++)
            {
                using var response = await host.Client.GetAsync("/bff/auth/login");
                statuses.Add(response.StatusCode);
            }

            Assert.Equal([HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.TooManyRequests], statuses);
            Assert.Single(host.Sink.Events, e => e.Level == LogEventLevel.Warning
                && e.MessageTemplate.Text.Contains("limits are counted per pod", StringComparison.Ordinal));
        }

        // A sign-out cannot be made durable: 503, the cookie stays (Identity is still asked to revoke).
        using var logout = await _a.LogoutAsync(cookie);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, logout.StatusCode);
        Assert.Null(Cookies.Get(logout, "company.refresh"));
    }

    [Fact]
    public async Task A_pod_that_starts_while_Redis_is_down_answers_503_not_401_for_a_valid_cookie()
    {
        var (signIn, state) = await _a.StartSignInAsync();
        var (cookie, _) = await _b.CompleteSignInAsync(signIn, state);
        await _container.StopAsync();

        // A new pod (no key ring loaded yet) cannot read the cookie: unknown, not invalid.
        await using var c = await BffHost.StartAsync("127.0.0.1:1", "down", _identity, waitForRedis: false);
        using var refresh = await c.RefreshAsync(cookie);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refresh.StatusCode);
        Assert.Null(Cookies.Get(refresh, "company.refresh"));
    }
}
