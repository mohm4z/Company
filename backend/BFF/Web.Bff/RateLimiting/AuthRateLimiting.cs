using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using BB.Redis;
using BB.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Web.Bff.Auth;

namespace Web.Bff.RateLimiting;

/// <summary>
/// Rate limits of Web.Bff's own endpoints, fixed windows: the sign-in surface (docs/plans/AUTH-PLAN.md §12), browser error
/// reports (docs/plans/LOGGING-PLAN.md §10, B6) per signed-in user. Round-2 A-07: a whole office behind one NAT or proxy shares
/// one IP address, so the buckets are per account (password posts), per sign-in (code exchange) and per session
/// (refresh), each with a per-IP fallback for requests that carry none; password posts also have a much larger per-IP
/// ceiling (<c>SignInPerIp</c>) against credential stuffing. Over the limit → <c>429</c>
/// problem details with <c>Retry-After</c>. Identity's lockout still protects each account on its own.
/// Limits come from the "RateLimiting" configuration section. <c>UseRateLimiter()</c> runs after authentication, so the
/// per-user policy sees the user. The counters live in the Coordination Redis (<see cref="RedisRateLimitStore"/>): a limit
/// holds across all pods; while Redis is unavailable each pod counts on its own.
/// </summary>
public static class AuthRateLimiting
{
    /// <summary>Password posts (<c>/identity/account/*</c>, gateway route): per account (the body's <c>userName</c>).</summary>
    public const string SignInPolicy = "sign-in";

    /// <summary>Password posts per client IP: the ceiling for one address, whatever the accounts (global limiter).</summary>
    public const string SignInPerIpPolicy = "sign-in-ip";

    /// <summary>Starting a sign-in and exchanging the code (<c>/bff/auth/login</c>, <c>/bff/auth/token</c>).</summary>
    public const string SignInFlowPolicy = "sign-in-flow";

    /// <summary><c>/bff/auth/refresh</c>.</summary>
    public const string RefreshPolicy = "refresh";

    /// <summary><c>/bff/client-errors</c>: 30 reports a minute per user (the token's <c>sub</c>).</summary>
    public const string ClientErrorsPolicy = "client-errors";

    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("RateLimiting");
        services.AddPlatformRedis(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<RedisRateLimitStore>();
        // Round-2 A-07: behind an ingress with no trusted proxy every request looks as if it came from the ingress, so
        // every per-IP bucket would be one bucket for all users. Refuse to start like that outside Development.
        services.AddOptions<TrustedProxyOptions>()
            .Bind(configuration.GetSection(TrustedProxyOptions.SectionName))
            .Validate<IHostEnvironment>(
                (proxies, environment) => environment.IsDevelopment() || proxies.IsConfigured,
                $"{TrustedProxyOptions.SectionName}: list the ingress / pod network in KnownNetworks (or the ingress in KnownProxies), "
                + "or set DirectClients when browsers connect to Web.Bff directly. Without it every user shares one rate-limit bucket.")
            .ValidateOnStart();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            var signIn = section.GetSection("SignIn").Get<Limit>() ?? new Limit(10, TimeSpan.FromMinutes(1));
            var signInPerIp = section.GetSection("SignInPerIp").Get<Limit>() ?? new Limit(300, TimeSpan.FromMinutes(1));
            var signInFlow = section.GetSection("SignInFlow").Get<Limit>() ?? new Limit(30, TimeSpan.FromMinutes(1));
            var signInFlowPerIp = section.GetSection("SignInFlowPerIp").Get<Limit>() ?? new Limit(600, TimeSpan.FromMinutes(1));
            var refresh = section.GetSection("Refresh").Get<Limit>() ?? new Limit(30, TimeSpan.FromMinutes(1));

            options.AddPolicy(SignInPolicy, http => http.Items[SignInAccountReader.ItemKey] is string account
                ? Partition(http, SignInPolicy, "account:" + account, signIn)
                : Partition(http, SignInPolicy, IpKey(http), signIn));
            // /bff/auth/login carries nothing yet: per IP, with a NAT-sized default. /bff/auth/token carries the
            // company.signin cookie of its sign-in: per sign-in.
            options.AddPolicy(SignInFlowPolicy, http => SignInCookieKey(http) is { } signInKey
                ? Partition(http, SignInFlowPolicy, signInKey, signInFlow)
                : Partition(http, SignInFlowPolicy, IpKey(http), signInFlowPerIp));
            // Per session: the refresh token in the company.refresh cookie (rotated on every refresh). A cookie this BFF
            // did not issue cannot be decrypted and falls back to the per-IP bucket.
            options.AddPolicy(RefreshPolicy, http => RefreshSessionKey(http) is { } sessionKey
                ? Partition(http, RefreshPolicy, sessionKey, refresh)
                : Partition(http, RefreshPolicy, IpKey(http), refresh));
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => IsPasswordPost(http.Request)
                ? Partition(http, SignInPerIpPolicy, IpKey(http), signInPerIp)
                : RateLimitPartition.GetNoLimiter("none"));
            AddPerUserPolicy(options, ClientErrorsPolicy, section.GetSection("ClientErrors").Get<Limit>() ?? new Limit(30, TimeSpan.FromMinutes(1)));

            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many attempts",
                        Detail = "Wait a moment and try again.",
                    },
                    options: null,
                    contentType: "application/problem+json",
                    cancellationToken);
            };
        });
        return services;
    }

    /// <summary>A password post through the gateway: <c>POST /identity/account/*</c>.</summary>
    internal static bool IsPasswordPost(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        && request.Path.StartsWithSegments("/identity/account", StringComparison.OrdinalIgnoreCase);

    private static string IpKey(HttpContext http) => "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown");

    private static string? RefreshSessionKey(HttpContext http)
    {
        var cookie = http.RequestServices.GetRequiredService<AuthCookies>().ReadRefreshToken(http.Request);
        return cookie.Token is { Length: > 0 } token ? "session:" + Hash(token) : null;
    }

    private static string? SignInCookieKey(HttpContext http) =>
        HttpMethods.IsPost(http.Request.Method) && http.Request.Cookies.TryGetValue(AuthCookies.SignInCookieName, out var value) && value is { Length: > 0 }
            ? "signin:" + Hash(value)
            : null;

    /// <summary>Short, irreversible key part: the counter key in Redis never holds a token.</summary>
    private static string Hash(string value) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));

    /// <summary>
    /// Partitioned by the signed-in user. The endpoints using it require authorization, so an anonymous request is refused
    /// before it is counted; the client IP is only a fallback.
    /// </summary>
    private static void AddPerUserPolicy(RateLimiterOptions options, string name, Limit limit) =>
        options.AddPolicy(name, http => Partition(
            http,
            name,
            http.User.FindFirst(TokenClaimTypes.Subject)?.Value is { Length: > 0 } subject
                ? "user:" + subject
                : "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            limit));

    private static RateLimitPartition<string> Partition(HttpContext http, string policy, string key, Limit limit)
    {
        var store = http.RequestServices.GetRequiredService<RedisRateLimitStore>();
        return RateLimitPartition.Get(key, partition => store.CreateLimiter(policy, partition, limit.PermitLimit, limit.Window));
    }

    /// <summary><paramref name="PermitLimit"/> requests per <paramref name="Window"/> and partition (client IP or user).</summary>
    private sealed record Limit(int PermitLimit, TimeSpan Window);
}
