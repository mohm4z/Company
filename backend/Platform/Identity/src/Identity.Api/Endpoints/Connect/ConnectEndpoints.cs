using System.Security.Claims;
using Identity.Api.OpenIdConnect;
using Identity.Application.Abstractions;
using Identity.Application.Features.Users;
using Identity.Application.Features.Users.Queries.GetUserById;
using Identity.Domain.Users;
using Identity.Domain.Users.Enums;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Identity.Api.Endpoints.Connect;

/// <summary>
/// The two OpenID Connect endpoints we handle ourselves (passthrough). OpenIddict validates the protocol (client,
/// redirect URI, PKCE, codes, refresh tokens) before these run; here we decide who the user is and what goes in the
/// token. Discovery, JWKS and revocation are served by OpenIddict alone.
/// </summary>
public static class ConnectEndpoints
{
    public static IEndpointRouteBuilder MapConnectEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMethods("/connect/authorize", [HttpMethods.Get, HttpMethods.Post], Authorize).ExcludeFromDescription();
        app.MapPost("/connect/token", Token).ExcludeFromDescription();
        return app;
    }

    /// <summary>
    /// Authorization endpoint: needs the one-shot sign-in cookie from <c>/account/login</c>. Without it, the browser is
    /// sent to the login page and comes back here. With it, a new session (OpenIddict authorization, id = <c>sid</c>) is
    /// opened and a code is returned to the client.
    /// </summary>
    private static async Task<IResult> Authorize(
        HttpContext http,
        IOptions<IdentityServerOptions> options,
        GetUserByIdQueryHandler getUser,
        IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations,
        CancellationToken cancellationToken)
    {
        var request = http.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        var signIn = await http.AuthenticateAsync(SessionCookie.Scheme);
        var user = signIn.Succeeded ? await FindActiveUserAsync(signIn.Principal, getUser, cancellationToken) : null;
        if (user is null)
        {
            if (signIn.Succeeded)
            {
                await http.SignOutAsync(SessionCookie.Scheme);
            }

            if (request.HasPromptValue(PromptValues.None))
            {
                return Forbid(Errors.LoginRequired, "The user is not signed in.");
            }

            return Results.Redirect(LoginPageUrl(options.Value.LoginPageUrl, http.Request.GetEncodedUrl()));
        }

        var application = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken)
            ?? throw new InvalidOperationException("The client application cannot be found.");

        var method = signIn.Principal!.FindFirstValue(SessionCookie.AuthenticationMethodClaim) ?? string.Empty;
        var provider = signIn.Principal!.FindFirstValue(SessionCookie.IdentityProviderClaim) ?? SessionCookie.LocalProvider;
        var scopes = request.GetScopes();

        // One authorization per sign-in: it is the session. Its id is the sid claim, and revoking it ends the session.
        var sessionIdentity = TokenClaims.Create(user, sessionId: string.Empty, method, provider);
        var authorization = await authorizations.CreateAsync(
            sessionIdentity,
            subject: user.Id.ToString(),
            client: (await applications.GetIdAsync(application, cancellationToken))!,
            type: AuthorizationTypes.AdHoc,
            scopes: scopes,
            cancellationToken);
        var sessionId = (await authorizations.GetIdAsync(authorization, cancellationToken))!;

        var identity = TokenClaims.Create(user, sessionId, method, provider);
        identity.SetScopes(scopes);
        identity.SetAuthorizationId(sessionId);

        // The sign-in cookie is used once: a new session always needs a new sign-in.
        await http.SignOutAsync(SessionCookie.Scheme);
        return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Token endpoint, for the authorization code and refresh token grants (users) and the client credentials grant
    /// (service tokens, <see cref="ServiceToken"/>). Every call re-reads the user: a disabled or
    /// deleted user gets no token, and profile changes reach the next token. A session older than the absolute limit
    /// cannot be refreshed (decision D9).
    /// </summary>
    private static async Task<IResult> Token(
        HttpContext http,
        IOptions<IdentityServerOptions> options,
        GetUserByIdQueryHandler getUser,
        IOpenIddictAuthorizationManager authorizations,
        ISessionStore sessions,
        IClock clock,
        CancellationToken cancellationToken)
    {
        var request = http.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
        if (request.IsClientCredentialsGrantType())
        {
            return ServiceToken(request, options.Value);
        }

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            throw new InvalidOperationException("The grant type is not supported.");
        }

        // The principal stored in the code or refresh token, already validated by OpenIddict.
        var principal = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal;
        var user = principal is null ? null : await FindActiveUserAsync(principal, getUser, cancellationToken, Claims.Subject);
        if (principal is null || user is null)
        {
            return Forbid(Errors.InvalidGrant, "The user is no longer allowed to sign in.");
        }

        var sessionId = principal.GetAuthorizationId()
            ?? throw new InvalidOperationException("The token is not attached to a session.");
        var authorization = await authorizations.FindByIdAsync(sessionId, cancellationToken);
        var openedAt = authorization is null ? null : await authorizations.GetCreationDateAsync(authorization, cancellationToken);
        if (openedAt is null || clock.UtcNow - openedAt.Value.UtcDateTime > options.Value.Tokens.SessionAbsoluteLifetime)
        {
            await sessions.RevokeAsync(new UserId(user.Id), sessionId, cancellationToken);
            return Forbid(Errors.InvalidGrant, "The session has expired. Sign in again.");
        }

        var identity = TokenClaims.Create(
            user,
            sessionId,
            principal.GetClaim(SessionCookie.AuthenticationMethodClaim) ?? string.Empty,
            principal.GetClaim(SessionCookie.IdentityProviderClaim) ?? SessionCookie.LocalProvider);
        identity.SetScopes(principal.GetScopes());
        identity.SetAuthorizationId(sessionId);

        return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// A service token for a machine client (docs/plans/INTEGRATION-PLAN.md §5.1). OpenIddict has already checked the client's
    /// secret, that it may use this grant and that it may ask for every requested scope. Here: at least one scope, only
    /// service scopes, and the token's audiences are the services those scopes give access to.
    /// </summary>
    private static IResult ServiceToken(OpenIddictRequest request, IdentityServerOptions options)
    {
        var client = options.MachineClients.FirstOrDefault(c => string.Equals(c.ClientId, request.ClientId, StringComparison.Ordinal));
        if (client is null)
        {
            return Forbid(Errors.UnauthorizedClient, "The client is not a machine client.");
        }

        var scopes = request.GetScopes();
        if (scopes.IsDefaultOrEmpty)
        {
            return Forbid(Errors.InvalidScope, "Ask for the scope of the service to call, e.g. sales.internal.");
        }

        var audiences = new List<string>();
        foreach (var scope in scopes)
        {
            if (!options.ServiceScopes.TryGetValue(scope, out var audience) || !client.Scopes.Contains(scope, StringComparer.Ordinal))
            {
                return Forbid(Errors.InvalidScope, $"The scope '{scope}' is not allowed for this client.");
            }

            audiences.Add(audience);
        }

        var identity = TokenClaims.CreateService(client.ClientId, scopes, audiences, options.Tokens.ServiceTokenLifetime);
        return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<UserDto?> FindActiveUserAsync(
        ClaimsPrincipal? principal, GetUserByIdQueryHandler getUser, CancellationToken cancellationToken, string claimType = ClaimTypes.NameIdentifier)
    {
        if (!Guid.TryParse(principal?.FindFirstValue(claimType), out var userId))
        {
            return null;
        }

        var result = await getUser.Handle(new GetUserByIdQuery(userId), cancellationToken);
        return result.IsSuccess && result.Value.Status == nameof(UserStatus.Active) ? result.Value : null;
    }

    private static string LoginPageUrl(string loginPage, string returnUrl)
    {
        if (string.IsNullOrWhiteSpace(loginPage))
        {
            throw new InvalidOperationException("Identity:LoginPageUrl is not configured.");
        }

        return QueryHelpers.AddQueryString(loginPage, "returnUrl", returnUrl);
    }

    private static IResult Forbid(string error, string description) =>
        Results.Forbid(
            new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
            }),
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
