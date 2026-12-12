using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Security.ServiceTokens;

/// <summary>
/// <see cref="IServiceTokenProvider"/> against the Identity service's token endpoint. Per (client, audience, scope):
/// <list type="bullet">
/// <item>a cached token is returned while less than <see cref="ServiceClientOptions.RenewAt"/> of its lifetime has passed;</item>
/// <item>after that, one renewal runs in the background and callers keep the still-valid token (no wait);</item>
/// <item>without a valid token, callers wait for the one request in flight (never one request per caller);</item>
/// <item>a failed renewal keeps the still-valid token and is retried after <see cref="ServiceClientOptions.RetryAfterFailure"/>.</item>
/// </list>
/// </summary>
internal sealed partial class ServiceTokenProvider(
    IHttpClientFactory httpClients,
    IOptions<ServiceClientOptions> options,
    TimeProvider time,
    ILogger<ServiceTokenProvider> logger) : IServiceTokenProvider
{
    internal const string HttpClientName = "BB.Security.ServiceTokens";

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public async ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        var settings = options.Value;
        var entry = _entries.GetOrAdd($"{settings.ClientId}|{audience}|{scope}", _ => new Entry());
        var now = time.GetUtcNow();

        Task<Token> pending;
        lock (entry)
        {
            var current = entry.Token;
            if (current is not null && now < current.RenewAt)
            {
                return current.Value;
            }

            var usable = current is not null && now < current.ExpiresAt;
            if (usable && now < entry.NextAttemptAt)
            {
                return current!.Value;
            }

            pending = entry.InFlight ??= RenewAsync(entry, audience, scope);
            if (usable)
            {
                // Renewal runs in the background; this call keeps the token that is still valid. Its failure is logged.
                _ = pending.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return current!.Value;
            }
        }

        var token = await pending.WaitAsync(cancellationToken);
        return token.Value;
    }

    private async Task<Token> RenewAsync(Entry entry, string audience, string scope)
    {
        // Yield first, so the caller's lock is released before any work (and InFlight is set before it completes).
        await Task.Yield();
        try
        {
            var token = await RequestAsync(audience, scope);
            lock (entry)
            {
                entry.Token = token;
                entry.InFlight = null;
            }

            return token;
        }
        catch (Exception exception)
        {
            lock (entry)
            {
                entry.InFlight = null;
                entry.NextAttemptAt = time.GetUtcNow() + options.Value.RetryAfterFailure;
            }

            TokenRequestFailed(logger, exception, audience, scope);
            throw exception as ServiceTokenException
                ?? new ServiceTokenException($"No service token for audience '{audience}', scope '{scope}'.", exception);
        }
    }

    private async Task<Token> RequestAsync(string audience, string scope)
    {
        var settings = options.Value;
        var issuedAt = time.GetUtcNow();
        using var timeout = new CancellationTokenSource(settings.RequestTimeout);
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
            ["scope"] = scope,
        });
        var http = httpClients.CreateClient(HttpClientName);
        using var response = await http.PostAsync(settings.TokenEndpoint, content, timeout.Token);
        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(timeout.Token);
        if (!response.IsSuccessStatusCode || string.IsNullOrEmpty(body?.AccessToken))
        {
            throw new ServiceTokenException(
                $"Identity refused a service token for '{settings.ClientId}' (scope '{scope}'): "
                + $"{(int)response.StatusCode} {body?.Error} {body?.ErrorDescription}".TrimEnd());
        }

        var lifetime = TimeSpan.FromSeconds(Math.Max(1, body.ExpiresIn ?? 60));
        TokenIssued(logger, settings.ClientId, audience, scope, (int)lifetime.TotalSeconds);
        return new Token(body.AccessToken, issuedAt + lifetime * settings.RenewAt, issuedAt + lifetime);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Service token for {ClientId}, audience {Audience}, scope {Scope}: valid {Seconds} s")]
    private static partial void TokenIssued(ILogger logger, string clientId, string audience, string scope, int seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Service token request failed for audience {Audience}, scope {Scope}")]
    private static partial void TokenRequestFailed(ILogger logger, Exception exception, string audience, string scope);

    private sealed record Token(string Value, DateTimeOffset RenewAt, DateTimeOffset ExpiresAt);

    private sealed class Entry
    {
        public Token? Token { get; set; }

        public Task<Token>? InFlight { get; set; }

        public DateTimeOffset NextAttemptAt { get; set; }
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int? ExpiresIn { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("error_description")]
        public string? ErrorDescription { get; set; }
    }
}
