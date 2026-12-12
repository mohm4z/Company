using System.Net;
using System.Text;
using BB.Security.ServiceTokens;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Security.Tests;

/// <summary>
/// <see cref="IServiceTokenProvider"/> (docs/plans/INTEGRATION-PLAN.md §5.1): one token per (client, audience, scope), cached,
/// renewed at 80 % of its lifetime without making callers wait, one request in flight per key, and a failure handled
/// without losing a token that is still valid.
/// </summary>
public sealed class ServiceTokenProviderTests
{
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeIdentity _identity = new();
    private readonly FailureLog _failures = new();

    [Fact]
    public async Task A_token_is_requested_once_and_then_served_from_the_cache()
    {
        var provider = Create();

        var first = await provider.GetTokenAsync("sales", "sales.internal");
        var second = await provider.GetTokenAsync("sales", "sales.internal");

        Assert.Equal("token-1", first);
        Assert.Equal(first, second);
        Assert.Equal(1, _identity.Requests);
        Assert.Contains("grant_type=client_credentials", _identity.LastBody, StringComparison.Ordinal);
        Assert.Contains("scope=sales.internal", _identity.LastBody, StringComparison.Ordinal);
        Assert.Contains("client_id=sales-api", _identity.LastBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_audience_and_scope_has_its_own_token()
    {
        var provider = Create();

        var sales = await provider.GetTokenAsync("sales", "sales.internal");
        var integration = await provider.GetTokenAsync("integration", "integration.invoke");

        Assert.NotEqual(sales, integration);
        Assert.Equal(2, _identity.Requests);
    }

    [Fact]
    public async Task Before_80_percent_of_the_lifetime_the_cached_token_is_kept()
    {
        var provider = Create();
        await provider.GetTokenAsync("sales", "sales.internal");

        _time.Advance(TimeSpan.FromMinutes(3.9));
        var token = await provider.GetTokenAsync("sales", "sales.internal");

        Assert.Equal("token-1", token);
        Assert.Equal(1, _identity.Requests);
    }

    [Fact]
    public async Task After_80_percent_the_token_is_renewed_in_the_background_and_the_caller_does_not_wait()
    {
        var provider = Create();
        await provider.GetTokenAsync("sales", "sales.internal");
        _identity.Gate = new TaskCompletionSource();

        _time.Advance(TimeSpan.FromMinutes(4.1));
        var whileRenewing = await provider.GetTokenAsync("sales", "sales.internal");
        _identity.Gate.SetResult();
        await _identity.WaitForRequestsAsync(2);
        var afterRenewal = await WaitForTokenAsync(provider, "token-2");

        Assert.Equal("token-1", whileRenewing);
        Assert.Equal("token-2", afterRenewal);
    }

    [Fact]
    public async Task An_expired_token_is_never_returned()
    {
        var provider = Create();
        await provider.GetTokenAsync("sales", "sales.internal");

        _time.Advance(TimeSpan.FromMinutes(5.5));
        var token = await provider.GetTokenAsync("sales", "sales.internal");

        Assert.Equal("token-2", token);
    }

    [Fact]
    public async Task A_burst_of_callers_without_a_token_makes_one_request()
    {
        var provider = Create();
        _identity.Gate = new TaskCompletionSource();

        var callers = Enumerable.Range(0, 50).Select(_ => provider.GetTokenAsync("sales", "sales.internal").AsTask()).ToList();
        await Task.Delay(100);
        _identity.Gate.SetResult();
        var tokens = await Task.WhenAll(callers);

        Assert.All(tokens, t => Assert.Equal("token-1", t));
        Assert.Equal(1, _identity.Requests);
    }

    [Fact]
    public async Task A_refusal_without_a_cached_token_fails_with_the_reason_but_never_the_secret()
    {
        var provider = Create();
        _identity.Status = HttpStatusCode.BadRequest;

        var error = await Assert.ThrowsAsync<ServiceTokenException>(() => provider.GetTokenAsync("sales", "sales.internal").AsTask());

        Assert.Contains("invalid_scope", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("test-secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_renewal_keeps_the_still_valid_token_and_is_retried_later()
    {
        var provider = Create();
        await provider.GetTokenAsync("sales", "sales.internal");
        _identity.Status = HttpStatusCode.ServiceUnavailable;

        _time.Advance(TimeSpan.FromMinutes(4.2));
        Assert.Equal("token-1", await provider.GetTokenAsync("sales", "sales.internal"));
        await _identity.WaitForRequestsAsync(2);
        // The renewal runs in the background: wait until its failure is recorded (the retry time is set before the
        // warning is logged). Moving the clock before that would set the retry time 5 s after the moved clock.
        await _failures.WaitAsync(1);
        // Within RetryAfterFailure: no new request.
        Assert.Equal("token-1", await provider.GetTokenAsync("sales", "sales.internal"));
        Assert.Equal(2, _identity.Requests);

        _identity.Status = HttpStatusCode.OK;
        _time.Advance(TimeSpan.FromSeconds(6));
        await provider.GetTokenAsync("sales", "sales.internal");
        Assert.Equal("token-3", await WaitForTokenAsync(provider, "token-3"));
    }

    [Fact]
    public void Missing_client_settings_stop_the_start()
    {
        using var services = Services(new Dictionary<string, string?> { ["Authentication:Authority"] = "http://identity.test/" });

        var error = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<ServiceClientOptions>>().Value);

        Assert.Contains("ClientId and ClientSecret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_token_endpoint_defaults_to_the_identity_authority()
    {
        using var services = Services(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://identity-api:8080/",
            ["ServiceClient:ClientId"] = "sales-api",
            ["ServiceClient:ClientSecret"] = "test-secret",
        });

        Assert.Equal("http://identity-api:8080/connect/token", services.GetRequiredService<IOptions<ServiceClientOptions>>().Value.TokenEndpoint);
    }

    private IServiceTokenProvider Create()
    {
        var services = Services(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://identity.test/",
            ["ServiceClient:ClientId"] = "sales-api",
            ["ServiceClient:ClientSecret"] = "test-secret",
        });
        return services.GetRequiredService<IServiceTokenProvider>();
    }

    private ServiceProvider Services(Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddLogging(logging => logging.AddProvider(_failures));
        services.AddSingleton<TimeProvider>(_time);
        services.AddServiceTokenProvider();
        services.AddHttpClient("BB.Security.ServiceTokens").ConfigurePrimaryHttpMessageHandler(() => _identity);
        return services.BuildServiceProvider();
    }

    private static async Task<string> WaitForTokenAsync(IServiceTokenProvider provider, string expected)
    {
        for (var i = 0; i < 100; i++)
        {
            var token = await provider.GetTokenAsync("sales", "sales.internal");
            if (token == expected)
            {
                return token;
            }

            await Task.Delay(20);
        }

        return await provider.GetTokenAsync("sales", "sales.internal");
    }

    /// <summary>Identity's token endpoint: token-1, token-2, … valid 300 s; or an OAuth error.</summary>
    private sealed class FakeIdentity : HttpMessageHandler
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public string LastBody { get; private set; } = string.Empty;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public TaskCompletionSource? Gate { get; set; }

        public async Task WaitForRequestsAsync(int count)
        {
            for (var i = 0; i < 200 && Requests < count; i++)
            {
                await Task.Delay(10);
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            var n = Interlocked.Increment(ref _requests);
            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            var json = Status == HttpStatusCode.OK
                ? $$"""{"access_token":"token-{{n}}","token_type":"Bearer","expires_in":300}"""
                : """{"error":"invalid_scope","error_description":"The scope is not allowed."}""";
            return new HttpResponseMessage(Status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Counts the provider's "Service token request failed" warnings.</summary>
    private sealed class FailureLog : ILoggerProvider, ILogger
    {
        private int _count;

        public async Task WaitAsync(int count)
        {
            for (var i = 0; i < 500 && Volatile.Read(ref _count) < count; i++)
            {
                await Task.Delay(10);
            }

            Assert.True(Volatile.Read(ref _count) >= count, $"{_count} token request failures logged, expected {count}");
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).StartsWith("Service token request failed", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
