using System.ComponentModel;
using System.Security.Claims;
using BB.Application.Paging;
using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Application.Features.Access;
using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.AsyncRequests.Commands;
using Integration.Application.Features.AsyncRequests.Queries;
using Integration.Domain.AsyncRequests.Enums;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.AsyncRequests;

/// <summary>
/// Async requests (docs/plans/INTEGRATION-PLAN.md §8, §11): what Integration.Worker received from callers' outboxes, its state
/// and attempts. <c>Failed</c> is the dead-letter state: an operator with <c>Integration.Messages.Replay</c> replays it
/// (same request id) or cancels an unfinished one. Both actions are audited.
/// </summary>
public static class AsyncRequestEndpoints
{
    public static IEndpointRouteBuilder MapAsyncRequestEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integration/async-requests").WithTags("Async requests");

        group.MapGet("/", ListAsyncRequests)
            .WithName("ListAsyncRequests")
            .WithSummary("List async requests, newest first")
            .WithDescription("Filters combine with AND. Pass the response's `nextCursor` as `cursor` for the next page (null on the last page).")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapGet("/{requestId:guid}", GetAsyncRequest)
            .WithName("GetAsyncRequest")
            .WithSummary("Get one async request with its attempts")
            .WithDescription("`attemptCalls` are the request's calls-log rows (oldest first). `payload` (masked) and `result` only with "
                + "Integration.Payloads.View.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapPost("/{requestId:guid}/replay", ReplayAsyncRequest)
            .WithName("ReplayAsyncRequest")
            .WithSummary("Replay a failed async request")
            .WithDescription("Only a Failed request: it becomes Pending again with the same request id (the vendor's idempotency key) "
                + "and a new round of attempts; its caller gets a second result. 409 in any other state.")
            .WithRequiredIdempotencyKey()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IntegrationPermissions.Replay);

        group.MapPost("/{requestId:guid}/cancel", CancelAsyncRequest)
            .WithName("CancelAsyncRequest")
            .WithSummary("Cancel an unfinished async request")
            .WithDescription("Only Pending, WaitingRetry or Paused: it becomes Cancelled and its caller gets a Cancelled result. An "
                + "attempt running at this moment may still reach the vendor, but its outcome is not saved. 409 in any other state.")
            .WithRequiredIdempotencyKey()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IntegrationPermissions.Replay);

        return app;
    }

    private static async Task<Results<Ok<CursorPage<AsyncRequestDto>>, ProblemHttpResult>> ListAsyncRequests(
        [Description("Pending, WaitingRetry, Paused, Succeeded, Failed or Cancelled.")] AsyncRequestState? state,
        [Description("Operation id, e.g. crm.upsert-customer.")] string? operation,
        [Description("Calling machine client, e.g. sales-api.")] string? caller,
        [Description("The caller's correlation id (e.g. a customer id).")] string? correlationId,
        [Description("The previous page's nextCursor; omit for the first page.")] string? cursor,
        [Description("Rows per page, 1-200. Default 50.")] int? pageSize,
        ClaimsPrincipal user,
        IPermissionChecker permissions,
        ListAsyncRequestsQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new ListAsyncRequestsQuery(new AsyncRequestFilter(state, operation, caller, correlationId), cursor, pageSize ?? 50), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        var access = IntegrationPermissions.IntegrationAccessOf(permissions, user);
        return TypedResults.Ok(result.Value with { Items = [.. result.Value.Items.Select(r => IntegrationActions.For(r, access))] });
    }

    private static async Task<Results<Ok<AsyncRequestDetailsDto>, ProblemHttpResult>> GetAsyncRequest(
        [Description("Request id.")] Guid requestId, ClaimsPrincipal user, IPermissionChecker permissions, GetAsyncRequestQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var access = IntegrationPermissions.IntegrationAccessOf(permissions, user);
        var result = await handler.Handle(requestId, access.CanViewPayloads, cancellationToken);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value with { Request = IntegrationActions.For(result.Value.Request, access) })
            : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<AsyncRequestStateDto>, ProblemHttpResult>> ReplayAsyncRequest(
        [Description("Request id.")] Guid requestId, ReplayAsyncRequestCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(requestId, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(new AsyncRequestStateDto(requestId, result.Value)) : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<AsyncRequestStateDto>, ProblemHttpResult>> CancelAsyncRequest(
        [Description("Request id.")] Guid requestId, CancelAsyncRequestCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(requestId, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(new AsyncRequestStateDto(requestId, result.Value)) : result.ToHttpProblem();
    }
}

/// <summary>The state an operator's action left the request in.</summary>
public sealed record AsyncRequestStateDto(Guid RequestId, AsyncRequestState State);
