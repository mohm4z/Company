using BB.Web;
using Identity.Api.OpenIdConnect;
using Identity.Api.Requests;
using Identity.Api.Responses;
using Identity.Application.Features.Account;
using Identity.Application.Features.Account.ChangePassword;
using Identity.Application.Features.Account.SignIn;
using Identity.Domain.Errors;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using SignInResult = Identity.Application.Features.Account.SignInResult;
using Microsoft.Extensions.Options;

namespace Identity.Api.Endpoints.Account;

/// <summary>
/// What the login page calls. A proven password gives the short-lived sign-in cookie (<see cref="SessionCookie"/>);
/// the browser then goes back to the authorization endpoint (<c>returnUrl</c>), which issues the code. No token here.
/// </summary>
public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/account").WithTags("Account");

        group.MapPost("/login", Login)
            .WithName("Login")
            .WithSummary("Sign in with a user name and password")
            .WithDescription("200 `Succeeded`: the sign-in cookie is set; send the browser to `returnUrl`. "
                + "200 `PasswordChangeRequired`: no sign-in yet; call /account/change-password. "
                + $"401: wrong user name or password, disabled user (one answer for all: `{IdentityErrorCodes.Account.InvalidCredentials.Code}` "
                + $"`{IdentityErrorCodes.Account.InvalidCredentials.Name}`), or locked out (`{IdentityErrorCodes.Account.LockedOut.Code}` "
                + $"`{IdentityErrorCodes.Account.LockedOut.Name}`, with `lockedUntilUtc`).")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/change-password", ChangePassword)
            .WithName("ChangePassword")
            .WithSummary("Change your own password")
            .WithDescription("Proves the current password and sets a new one, then signs in like /account/login. "
                + "400: the new password breaks the policy (`errors.NewPassword`). 401: as for login.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        // Cast: a (HttpContext) => Task<T> method would otherwise bind as a RequestDelegate and drop the result.
        group.MapPost("/logout", (Func<HttpContext, Task<NoContent>>)Logout)
            .WithName("Logout")
            .WithSummary("Drop the sign-in cookie")
            .WithDescription("Sessions already opened are ended by revoking their refresh token (Web.Bff's sign-out).");

        return app;
    }

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> Login(
        LoginRequest request, HttpContext http, IOptions<IdentityServerOptions> options, SignInCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new SignInCommand(request.UserName, request.Password), cancellationToken);
        return await CompleteAsync(result, request.ReturnUrl, http, options.Value);
    }

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> ChangePassword(
        ChangePasswordRequest request, HttpContext http, IOptions<IdentityServerOptions> options, ChangePasswordCommandHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new ChangePasswordCommand(request.UserName, request.CurrentPassword, request.NewPassword), cancellationToken);
        return result.IsSuccess
            ? await CompleteAsync(result.Value, request.ReturnUrl, http, options.Value)
            : result.ToProblem();
    }

    private static async Task<NoContent> Logout(HttpContext http)
    {
        await http.SignOutAsync(SessionCookie.Scheme);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> CompleteAsync(
        SignInResult result, string? returnUrl, HttpContext http, IdentityServerOptions options)
    {
        switch (result.Status)
        {
            case SignInStatus.Succeeded:
                await SessionCookie.SignInAsync(http, result.UserId!.Value, AuthenticationMethods.Password, SessionCookie.LocalProvider);
                return TypedResults.Ok(new LoginResponse(nameof(SignInStatus.Succeeded), SafeReturnUrl(returnUrl, http.Request, options)));

            case SignInStatus.PasswordChangeRequired:
                return TypedResults.Ok(new LoginResponse(nameof(SignInStatus.PasswordChangeRequired), null));

            case SignInStatus.LockedOut:
                var locked = PlatformProblems.Of(IdentityErrorCodes.Account.LockedOut);
                locked.ProblemDetails.Extensions["lockedUntilUtc"] = result.LockedUntilUtc;
                return locked;

            default:
                return PlatformProblems.Of(IdentityErrorCodes.Account.InvalidCredentials);
        }
    }

    /// <summary>
    /// Only our own authorization endpoint is a valid place to continue to (no open redirect): the configured issuer's,
    /// or this request's host as seen through the gateway.
    /// </summary>
    private static string? SafeReturnUrl(string? returnUrl, HttpRequest request, IdentityServerOptions options)
    {
        if (string.IsNullOrWhiteSpace(returnUrl) || !Uri.TryCreate(returnUrl, UriKind.Absolute, out var target))
        {
            return null;
        }

        Uri[] allowed =
        [
            new(new Uri(options.Issuer), "connect/authorize"),
            new($"{request.Scheme}://{request.Host}{request.PathBase}/connect/authorize"),
        ];
        return allowed.Any(endpoint => Uri.Compare(
                endpoint, target, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
            ? target.AbsoluteUri
            : null;
    }
}
