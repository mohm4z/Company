using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Serilog.Events;
using StackExchange.Redis;
using Web.Bff.Auth;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §8 / §11 C5: two Web.Bff hosts (pods A and B) on one Redis share the Data Protection
/// key ring, coordinate refreshes (one Identity call per refresh token across pods), honour sign-out on every pod and
/// count rate limits together. Each test is its own deployment: a fresh <c>Redis:Environment</c> prefix.
/// Testcontainers Valkey: Docker must run.
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class SharedStateTests(RedisContainerFixture redis) : IAsyncLifetime
{
    private readonly FakeIdentity _identity = new();
    private readonly TestCertificate _certificate = new();
    private readonly string _environment = "t" + Guid.NewGuid().ToString("N")[..10];
    private BffHost _a = null!;
    private BffHost _b = null!;

    public async Task InitializeAsync()
    {
        _a = await StartHostAsync();
        // B starts once A has created the ring's first key (a real rollout starts from an existing ring).
        await _a.StartSignInAsync();
        _b = await StartHostAsync();
    }

    public async Task DisposeAsync()
    {
        await _a.DisposeAsync();
        await _b.DisposeAsync();
        _certificate.Dispose();
    }

    [Fact]
    public async Task A_cookie_issued_by_A_is_read_by_B_and_the_key_ring_is_in_redis_encrypted()
    {
        // Sign-in started on A, code exchanged on B (B reads A's sign-in cookie), refresh on A (reads B's refresh cookie).
        var (signIn, state) = await _a.StartSignInAsync();
        var (refreshCookie, _) = await _b.CompleteSignInAsync(signIn, state);

        using var refreshed = await _a.RefreshAsync(refreshCookie);

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(1, _identity.RefreshCalls);
        var ring = $"{_environment}:dp:web-bff";
        Assert.Contains(ring, redis.Keys($"{_environment}:dp:*"));
        var keys = await redis.Admin.GetDatabase().ListRangeAsync(ring);
        Assert.NotEmpty(keys);
        // At rest every key is encrypted with the certificate: no plain <masterKey> value.
        Assert.All(keys, key => Assert.Contains("EncryptedData", key.ToString(), StringComparison.Ordinal));
        Assert.Equal(-1, (long)(await redis.Admin.GetDatabase().KeyTimeToLiveAsync(ring) is { } ttl ? ttl.TotalMilliseconds : -1));
    }

    [Fact]
    public async Task Concurrent_refreshes_with_one_cookie_on_A_and_B_make_one_Identity_call_and_get_the_same_tokens()
    {
        var cookie = await SignInAsync();
        _identity.HoldRefreshes();

        var calls = new[] { _a, _b, _a, _b }.Select(host => host.RefreshAsync(cookie)).ToList();
        await _identity.RefreshArrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(300); // every request is in: one owner, the others waiting
        _identity.ReleaseRefreshes();
        var responses = await Task.WhenAll(calls);

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, _identity.RefreshCalls);
        var tokens = await Task.WhenAll(responses.Select(response => response.Content.ReadFromJsonAsync<AccessTokenResponse>()));
        Assert.Single(tokens.Select(token => token!.AccessToken).Distinct());
        Assert.All(responses, response => Assert.Equal("no-store", response.Headers.CacheControl?.ToString()));

        // Within the sharing window the same old cookie (a retry, a late tab) gets the same tokens without a new call.
        using var late = await _b.RefreshAsync(cookie);
        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.Equal(tokens[0]!.AccessToken, (await late.Content.ReadFromJsonAsync<AccessTokenResponse>())!.AccessToken);
        Assert.Equal(1, _identity.RefreshCalls);

        // The rotated cookie works on the other pod.
        using var next = await _a.RefreshAsync(Cookies.Get(responses[1], "company.refresh")!);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(2, _identity.RefreshCalls);
    }

    [Fact]
    public async Task Nothing_identifying_the_refresh_token_is_stored_in_clear()
    {
        var cookie = await SignInAsync();
        using var refreshed = await _a.RefreshAsync(cookie);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        var database = redis.Admin.GetDatabase();
        var keys = redis.Keys($"{_environment}:bff:*");
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            Assert.True((await database.KeyTimeToLiveAsync(key)).HasValue, $"{key} has no TTL");
            var value = await database.StringGetAsync(key);
            foreach (var token in _identity.Issued)
            {
                Assert.DoesNotContain(token, key, StringComparison.Ordinal);
                Assert.DoesNotContain(token, value.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("at-", value.ToString(), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task A_sign_out_racing_a_refresh_leaves_neither_the_old_nor_the_new_cookie_able_to_refresh()
    {
        var cookie = await SignInAsync();
        _identity.HoldRefreshes();

        // A owns the refresh and is waiting for Identity; meanwhile the user signs out on B.
        var refresh = _a.RefreshAsync(cookie);
        await _identity.RefreshArrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var logout = await _b.LogoutAsync(cookie);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        _identity.ReleaseRefreshes();
        using var refreshed = await refresh;

        // A withheld the successor Identity issued after the sign-out and revoked it there.
        Assert.Equal(HttpStatusCode.Unauthorized, refreshed.StatusCode);
        Assert.Null(Cookies.Get(refreshed, "company.refresh") is { Length: > 0 } value ? value : null);
        var successor = _identity.Issued[^1];
        Assert.Contains(successor, _identity.Revoked);

        foreach (var host in new[] { _a, _b })
        {
            using var again = await host.RefreshAsync(cookie);
            Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        }

        Assert.Equal(1, _identity.RefreshCalls);
    }

    [Fact]
    public async Task Signing_out_with_an_older_cookie_after_a_refresh_revokes_the_newer_one_on_every_pod()
    {
        var oldCookie = await SignInAsync();
        using var refreshed = await _a.RefreshAsync(oldCookie);
        var newCookie = Cookies.Get(refreshed, "company.refresh")!;
        var successor = _identity.Issued[^1];

        // A second tab still holds the old cookie and signs out on B, within the sharing window.
        using var logout = await _b.LogoutAsync(oldCookie);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains(successor, _identity.Revoked);

        foreach (var host in new[] { _a, _b })
        {
            foreach (var cookie in new[] { oldCookie, newCookie })
            {
                using var again = await host.RefreshAsync(cookie);
                Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
            }
        }

        // Refused by the revocation in Redis: Identity was not asked again.
        Assert.Equal(1, _identity.RefreshCalls);
    }

    [Fact]
    public async Task When_the_owner_died_after_Identity_took_the_token_the_other_pod_answers_401_without_calling_Identity()
    {
        var cookie = await SignInAsync();
        var fingerprint = Fingerprint(_identity.Issued[^1]);
        // A pod claimed the token, sent it to Identity and vanished: its claim is there, its lock is about to expire.
        var database = redis.Admin.GetDatabase();
        await database.StringSetAsync($"{_environment}:bff:refresh:{fingerprint}:claim", "owner:dead", TimeSpan.FromHours(1));
        await database.StringSetAsync($"{_environment}:bff:refresh:{fingerprint}:lock", "dead", TimeSpan.FromMilliseconds(600));

        var started = DateTime.UtcNow;
        using var waited = await _b.RefreshAsync(cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, waited.StatusCode);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(400), "B waited for the owner's lock");
        Assert.Equal(string.Empty, Cookies.Get(waited, "company.refresh"));
        using var later = await _a.RefreshAsync(cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, later.StatusCode);
        Assert.Equal(0, _identity.RefreshCalls);
        Assert.Contains(_b.Sink.Events, e => e.Level == LogEventLevel.Warning && e.MessageTemplate.Text.Contains("stopped before storing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_caller_that_goes_away_does_not_cancel_the_shared_refresh()
    {
        var cookie = await SignInAsync();
        _identity.HoldRefreshes();
        using var gone = new CancellationTokenSource();

        var first = _a.RefreshAsync(cookie, gone.Token);
        await _identity.RefreshArrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var second = _b.RefreshAsync(cookie);
        await Task.Delay(200);
        _identity.ReleaseRefreshes();

        using var response = await second;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, _identity.RefreshCalls);
    }

    [Fact]
    public async Task Identity_unreachable_answers_503_keeps_the_cookie_and_a_later_refresh_calls_Identity_again()
    {
        var cookie = await SignInAsync();
        _identity.Down = true;

        using var unavailable = await _a.RefreshAsync(cookie);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Null(Cookies.Get(unavailable, "company.refresh"));

        _identity.Down = false;
        await Task.Delay(1100); // the "unavailable" answer is shared for one second
        using var refreshed = await _b.RefreshAsync(cookie);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }

    [Fact]
    public async Task The_rate_limit_is_counted_across_both_pods()
    {
        await using var a = await StartHostAsync(new Dictionary<string, string?> { ["RateLimiting:SignInFlowPerIp:PermitLimit"] = "4" }, "rl");
        await using var b = await StartHostAsync(new Dictionary<string, string?> { ["RateLimiting:SignInFlowPerIp:PermitLimit"] = "4" }, "rl");

        var statuses = new List<HttpStatusCode>();
        foreach (var host in new[] { a, b, a, b, a, b })
        {
            using var response = await host.Client.GetAsync("/bff/auth/login");
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.True(int.Parse(response.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture) is > 0 and <= 60);
            }
        }

        Assert.Equal(
            [HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.Redirect, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests],
            statuses);
        var counters = redis.Keys($"{_environment}rl:ratelimit:sign-in-flow:*");
        var counter = Assert.Single(counters);
        // The partition (client IP) is hashed: {env}:ratelimit:{policy}:{16 hex}:{window}.
        Assert.Matches("^[a-z0-9]+:ratelimit:sign-in-flow:[0-9a-f]{16}:[0-9]+$", counter);
        Assert.True((await redis.Admin.GetDatabase().KeyTimeToLiveAsync(counter)) <= TimeSpan.FromMinutes(1));
    }

    private Task<BffHost> StartHostAsync(IReadOnlyDictionary<string, string?>? settings = null, string suffix = "") =>
        BffHost.StartAsync(redis.ConnectionString, _environment + suffix, _identity, _certificate, settings);

    private async Task<string> SignInAsync()
    {
        var (signIn, state) = await _a.StartSignInAsync();
        return (await _b.CompleteSignInAsync(signIn, state)).RefreshCookie;
    }

    private static string Fingerprint(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
