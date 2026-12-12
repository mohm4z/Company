using System.Security.Cryptography;
using System.Text;
using BB.Application.Security;
using BB.Security;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Platform.Authorization.Client.Enforcement;
using Web.Bff.RateLimiting;

namespace Web.Bff.Auth;

/// <summary>
/// <c>/bff/auth/*</c>: the frontend's sign-in contract (docs/plans/AUTH-PLAN.md §6.1, §6.4; <c>frontend/src/app/auth/authApi.ts</c>).
/// Web.Bff is the confidential client <c>web-bff</c> of Identity: authorization code + PKCE (S256), the refresh token
/// kept in an HttpOnly cookie, the access token handed to the SPA.
/// </summary>
public static class AuthEndpoints
{
    private const int MaxStateLength = 1024;

    public static IEndpointRouteBuilder MapBffAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(AuthCookies.Path);

        group.MapGet("/login", Login).AllowAnonymous().RequireRateLimiting(AuthRateLimiting.SignInFlowPolicy);
        group.MapPost("/token", ExchangeCode).AllowAnonymous().RequireRateLimiting(AuthRateLimiting.SignInFlowPolicy);
        group.MapPost("/refresh", Refresh).AllowAnonymous().RequireRateLimiting(AuthRateLimiting.RefreshPolicy);
        group.MapPost("/logout", Logout).AllowAnonymous();
        group.MapGet("/me", Me).RequireAuthorization();

        return app;
    }

    /// <summary>
    /// Starts a sign-in: new PKCE verifier and state in the sign-in cookie, then the browser goes to Identity's
    /// authorization endpoint (through the gateway). Identity shows the login page when there is no sign-in yet.
    /// </summary>
    private static Results<RedirectHttpResult, ProblemHttpResult> Login(
        string? returnUrl, string? state, HttpContext http, AuthCookies cookies, IOptions<BffAuthOptions> options)
    {
        var settings = options.Value;
        var redirectUri = string.IsNullOrEmpty(returnUrl) ? settings.RedirectUris.FirstOrDefault() : returnUrl;
        if (redirectUri is null || !settings.RedirectUris.Contains(redirectUri, StringComparer.Ordinal))
        {
            return BadRequest("Unknown returnUrl", "returnUrl must be one of the registered callback URLs.");
        }

        if (state is { Length: > MaxStateLength })
        {
            return BadRequest("State too long", $"state can be at most {MaxStateLength} characters.");
        }

        // 256 random bits each (RFC 7636 §4.1). The app's own state (the page to come back to) is kept as given.
        var codeVerifier = Base64UrlTextEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        state = string.IsNullOrEmpty(state) ? Base64UrlTextEncoder.Encode(RandomNumberGenerator.GetBytes(16)) : state;
        try
        {
            cookies.SetAuthorizationRequest(http.Response, new AuthorizationRequest(codeVerifier, state, redirectUri));
        }
        catch (Exception ex) when (AuthCookies.IsKeyRingUnavailable(ex))
        {
            // This pod could not load the key ring yet (Coordination Redis down since it started).
            return Unavailable();
        }

        var authorizeUrl = QueryHelpers.AddQueryString(settings.BrowserAuthorizationEndpoint, new Dictionary<string, string?>
        {
            ["client_id"] = settings.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["scope"] = settings.Scope,
            ["state"] = state,
            ["code_challenge"] = Base64UrlTextEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier))),
            ["code_challenge_method"] = "S256",
        });
        return TypedResults.Redirect(authorizeUrl);
    }

    /// <summary>
    /// The callback's code → tokens. Only for the browser that started the sign-in (its cookie holds the verifier), with
    /// the same <c>state</c>, and only for a response issued by our Identity (<c>iss</c>, RFC 9207).
    /// </summary>
    private static async Task<Results<Ok<AccessTokenResponse>, ProblemHttpResult>> ExchangeCode(
        TokenRequest request,
        HttpContext http,
        AuthCookies cookies,
        IdentityTokenClient identity,
        IOptions<PlatformAuthenticationOptions> authentication,
        CancellationToken cancellationToken)
    {
        var started = cookies.TakeAuthorizationRequest(http);
        if (started is null)
        {
            return BadRequest("No sign-in in progress", "The sign-in expired or was started in another browser. Start again.");
        }

        if (string.IsNullOrEmpty(request.Code) || !string.Equals(request.State, started.State, StringComparison.Ordinal))
        {
            return BadRequest("Invalid callback", "The callback does not match the sign-in that was started.");
        }

        if (!SameIssuer(request.Iss, authentication.Value.Authority))
        {
            return BadRequest("Invalid callback", "The authorization response was not issued by our Identity service.");
        }

        var result = await identity.ExchangeCodeAsync(request.Code, started.CodeVerifier, started.RedirectUri, cancellationToken);
        if (!result.Succeeded)
        {
            return result.Error == IdentityTokenClient.Unavailable
                ? Unavailable()
                : BadRequest("Sign-in failed", "The authorization code was refused. Start again.");
        }

        return Issue(http, cookies, result);
    }

    /// <summary>
    /// New access token from the refresh cookie (rotated on every use; one call to Identity per token across every pod,
    /// <see cref="RefreshCoordinator"/>). 401 when the session is over; 503 (cookie kept, try again) when Identity or the
    /// Coordination Redis is unavailable.
    /// </summary>
    private static async Task<Results<Ok<AccessTokenResponse>, ProblemHttpResult>> Refresh(
        HttpContext http, AuthCookies cookies, RefreshCoordinator coordinator, CancellationToken cancellationToken)
    {
        var cookie = cookies.ReadRefreshToken(http.Request);
        if (cookie.KeysUnavailable)
        {
            return Unavailable();
        }

        if (cookie.Token is null)
        {
            return SessionEnded();
        }

        var result = await coordinator.RefreshAsync(cookie.Token, cancellationToken);
        if (result.Succeeded)
        {
            return Issue(http, cookies, result);
        }

        if (result.Error == IdentityTokenClient.Unavailable)
        {
            return Unavailable();
        }

        cookies.DeleteRefreshToken(http.Response);
        return SessionEnded();
    }

    /// <summary>
    /// Sign-out: the session's whole refresh chain is marked revoked for every pod (<see cref="RefreshCoordinator.RevokeChainAsync"/>),
    /// then Identity revokes the refresh token(s) and ends its session, and the cookie is removed (204). When the
    /// revocation cannot be stored (Coordination Redis down) Identity is still asked to revoke, but the answer is 503 and
    /// the cookie stays, so the sign-out can be repeated.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Logout(
        HttpContext http, AuthCookies cookies, IdentityTokenClient identity, RefreshCoordinator coordinator, CancellationToken cancellationToken)
    {
        var cookie = cookies.ReadRefreshToken(http.Request);
        if (cookie.KeysUnavailable)
        {
            return Unavailable();
        }

        if (cookie.Token is not null)
        {
            var revocation = await coordinator.RevokeChainAsync(cookie.Token);
            foreach (var newer in revocation.NewerRefreshTokens)
            {
                await identity.RevokeAsync(newer, cancellationToken);
            }

            await identity.RevokeAsync(cookie.Token, cancellationToken);
            if (!revocation.Durable)
            {
                return TypedResults.Problem(
                    title: "Sign-out incomplete", detail: "Try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        cookies.DeleteRefreshToken(http.Response);
        cookies.TakeAuthorizationRequest(http);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The signed-in user, from the access token, with their effective permissions from this gateway's own copy of the
    /// Authorization snapshots (docs/plans/AUTH-PLAN.md §7): never from the token. 503 until that copy has been read.
    /// </summary>
    private static Results<Ok<CurrentUserResponse>, ProblemHttpResult> Me(ICurrentUser user, IPermissionChecker permissions, HttpContext http)
    {
        if (!permissions.IsReady)
        {
            return TypedResults.Problem(
                title: "Permissions loading", detail: "Try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new CurrentUserResponse(
            user.RequiredUserId.ToString(),
            user.Name ?? user.UserName ?? string.Empty,
            user.Email ?? string.Empty,
            [.. permissions.GetPermissions(http.User).Order(StringComparer.Ordinal)]));
    }

    private static Ok<AccessTokenResponse> Issue(HttpContext http, AuthCookies cookies, TokenResult result)
    {
        if (!string.IsNullOrEmpty(result.RefreshToken))
        {
            cookies.SetRefreshToken(http.Response, result.RefreshToken);
        }

        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new AccessTokenResponse(result.AccessToken!, result.ExpiresIn));
    }

    private static bool SameIssuer(string? iss, string authority) =>
        Uri.TryCreate(iss, UriKind.Absolute, out var received)
        && Uri.TryCreate(authority, UriKind.Absolute, out var expected)
        && string.Equals(received.AbsoluteUri.TrimEnd('/'), expected.AbsoluteUri.TrimEnd('/'), StringComparison.Ordinal);

    private static ProblemHttpResult BadRequest(string title, string detail) =>
        TypedResults.Problem(title: title, detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private static ProblemHttpResult SessionEnded() =>
        TypedResults.Problem(title: "Session ended", detail: "Sign in again.", statusCode: StatusCodes.Status401Unauthorized);

    private static ProblemHttpResult Unavailable() =>
        TypedResults.Problem(title: "Sign-in service unavailable", detail: "Try again shortly.", statusCode: StatusCodes.Status503ServiceUnavailable);
}
