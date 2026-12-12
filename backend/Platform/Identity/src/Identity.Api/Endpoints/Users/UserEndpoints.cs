using System.ComponentModel;
using BB.Application.Paging;
using BB.Web;
using BB.Web.Idempotency;
using Identity.Api.Authorization;
using Identity.Api.OpenIdConnect;
using Identity.Api.Requests;
using Identity.Api.Responses;
using Identity.Application.Abstractions;
using Identity.Application.Features.Users;
using Identity.Application.Features.Users.Commands.CreateUser;
using Identity.Application.Features.Users.Commands.DisableUser;
using Identity.Application.Features.Users.Commands.EnableUser;
using Identity.Application.Features.Users.Commands.ResetPassword;
using Identity.Application.Features.Users.Commands.RevokeUserSessions;
using Identity.Application.Features.Users.Commands.UnlockUser;
using Identity.Application.Features.Users.Commands.UpdateUser;
using Identity.Application.Features.Users.Queries.GetUserById;
using Identity.Application.Features.Users.Queries.ListUserSessions;
using Identity.Application.Features.Users.Queries.ListUsers;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Identity.Api.Endpoints.Users;

/// <summary>Users admin API (used by the admin console in phase 4). Thin: binds input, calls the handler, maps the result.</summary>
public static class UserEndpoints
{
    // Access token from this server (AdminApiPolicy) plus a permission per endpoint (docs/plans/AUTH-PLAN.md §7):
    // reads need Identity.Users.View (or Manage, or Sessions.Manage to find a user), changes Identity.Users.Manage,
    // sessions Identity.Sessions.Manage.
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/users")
            .WithTags("Users")
            .RequireAuthorization(OpenIdConnectServerExtensions.AdminApiPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", ListUsers)
            .WithName("ListUsers")
            .WithSummary("List users")
            .WithDescription("One page of users ordered by user name. `search` matches user name, email or display name "
                + "(case-insensitive); `status` is `Active` or `Disabled`. Also readable with `Identity.Sessions.Manage`, "
                + "to find the user whose sessions to manage.")
            .RequirePermission(IdentityPermissions.UsersView, IdentityPermissions.UsersManage, IdentityPermissions.SessionsManage);

        group.MapGet("/{id:guid}", GetUserById)
            .WithName("GetUserById")
            .WithSummary("Get a user")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.UsersView, IdentityPermissions.UsersManage, IdentityPermissions.SessionsManage);

        group.MapPost("/", CreateUser)
            .WithIdempotency()
            .WithName("CreateUser")
            .WithSummary("Create a local user")
            .WithDescription("The initial password is temporary: the user must change it at the first sign-in. "
                + "400: invalid fields (`errors` is keyed by field). 409: user name or email already used.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IdentityPermissions.UsersManage);

        group.MapPut("/{id:guid}", UpdateUser)
            .WithName("UpdateUser")
            .WithSummary("Update a user's email and display name")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IdentityPermissions.UsersManage);

        group.MapPost("/{id:guid}/disable", DisableUser)
            .WithName("DisableUser")
            .WithSummary("Disable a user")
            .WithDescription("The user can no longer sign in, and every open session ends (refresh tokens stop working).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.UsersManage);

        group.MapPost("/{id:guid}/enable", EnableUser)
            .WithName("EnableUser")
            .WithSummary("Enable a disabled user")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.UsersManage);

        group.MapPost("/{id:guid}/reset-password", ResetPassword)
            .WithName("ResetPassword")
            .WithSummary("Set a temporary password")
            .WithDescription("Unlocks the user, ends their sessions, and makes them choose a new password at the next sign-in.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.UsersManage);

        group.MapPost("/{id:guid}/unlock", UnlockUser)
            .WithName("UnlockUser")
            .WithSummary("End a lockout early")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.UsersManage);

        group.MapGet("/{id:guid}/sessions", ListUserSessions)
            .WithName("ListUserSessions")
            .WithSummary("List a user's sessions")
            .WithDescription("Newest first, at most 50. A session is one sign-in; its id is the `sid` claim of its tokens.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.SessionsManage);

        group.MapDelete("/{id:guid}/sessions/{sessionId}", RevokeUserSession)
            .WithName("RevokeUserSession")
            .WithSummary("End one session")
            .WithDescription("Its refresh token stops working at once; access tokens already issued expire within 15 minutes.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.SessionsManage);

        group.MapDelete("/{id:guid}/sessions", RevokeUserSessions)
            .WithName("RevokeUserSessions")
            .WithSummary("End every session of a user")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IdentityPermissions.SessionsManage);

        return app;
    }

    private static async Task<Ok<PagedResult<UserDto>>> ListUsers(
        [Description("Text to look for in user name, email or display name.")] string? search,
        [Description("`Active` or `Disabled`. Default: both.")] string? status,
        [Description("1-based page number. Default 1.")] int? page,
        [Description("Rows per page, 1-100. Default 10.")] int? pageSize,
        ListUsersQueryHandler handler,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.Handle(new ListUsersQuery(search, status, page ?? 1, pageSize ?? 10), cancellationToken));

    private static async Task<Results<Ok<UserDto>, ProblemHttpResult>> GetUserById(
        [Description("User id.")] Guid id, GetUserByIdQueryHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new GetUserByIdQuery(id), cancellationToken));

    private static async Task<Results<Created<UserDto>, ProblemHttpResult>> CreateUser(
        CreateUserRequest request, CreateUserCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new CreateUserCommand(request.UserName, request.Email, request.DisplayName, request.InitialPassword), cancellationToken);
        return result.IsSuccess ? TypedResults.Created($"/users/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<Results<Ok<UserDto>, ProblemHttpResult>> UpdateUser(
        [Description("User id.")] Guid id, UpdateUserRequest request, UpdateUserCommandHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new UpdateUserCommand(id, request.Email, request.DisplayName, request.Version), cancellationToken));

    private static async Task<Results<Ok<UserDto>, ProblemHttpResult>> DisableUser(
        [Description("User id.")] Guid id, DisableUserCommandHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new DisableUserCommand(id), cancellationToken));

    private static async Task<Results<Ok<UserDto>, ProblemHttpResult>> EnableUser(
        [Description("User id.")] Guid id, EnableUserCommandHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new EnableUserCommand(id), cancellationToken));

    private static async Task<Results<Ok<UserDto>, ProblemHttpResult>> ResetPassword(
        [Description("User id.")] Guid id, ResetPasswordRequest request, ResetPasswordCommandHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new ResetPasswordCommand(id, request.NewPassword), cancellationToken));

    private static async Task<Results<Ok<UserDto>, ProblemHttpResult>> UnlockUser(
        [Description("User id.")] Guid id, UnlockUserCommandHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new UnlockUserCommand(id), cancellationToken));

    private static async Task<Results<Ok<IReadOnlyList<SessionDto>>, ProblemHttpResult>> ListUserSessions(
        [Description("User id.")] Guid id, ListUserSessionsQueryHandler handler, CancellationToken cancellationToken) =>
        ToOk(await handler.Handle(new ListUserSessionsQuery(id), cancellationToken));

    private static async Task<Results<NoContent, ProblemHttpResult>> RevokeUserSession(
        [Description("User id.")] Guid id, [Description("Session id (`sid`).")] string sessionId,
        RevokeUserSessionsCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new RevokeUserSessionsCommand(id, sessionId), cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem();
    }

    private static async Task<Results<Ok<RevokeSessionsResponse>, ProblemHttpResult>> RevokeUserSessions(
        [Description("User id.")] Guid id, RevokeUserSessionsCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new RevokeUserSessionsCommand(id, null), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(new RevokeSessionsResponse(result.Value)) : result.ToProblem();
    }

    private static Results<Ok<T>, ProblemHttpResult> ToOk<T>(BB.Domain.Result<T> result) =>
        result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
}
