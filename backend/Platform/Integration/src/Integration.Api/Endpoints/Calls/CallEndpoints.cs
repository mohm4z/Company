using System.ComponentModel;
using System.Security.Claims;
using BB.Application.Paging;
using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Application.Features.Calls;
using Integration.Application.Features.Calls.Queries;
using Integration.Application.Features.Calls.Queries.GetCall;
using Integration.Application.Features.Calls.Queries.ListCalls;
using Integration.Domain.Calls.Enums;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Calls;

/// <summary>
/// The calls log (docs/plans/INTEGRATION-PLAN.md §10 <c>INT_CALLS</c>, §11): every sync call, async attempt, inbound message
/// and connection test, kept 30 days. Metadata needs View (or Manage); the masked request and response bodies are
/// returned only to callers who also have <c>Integration.Payloads.View</c>.
/// </summary>
public static class CallEndpoints
{
    public static IEndpointRouteBuilder MapCallEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integration/calls").WithTags("Calls");

        group.MapGet("/", ListCalls)
            .WithName("ListCalls")
            .WithSummary("List calls, newest first")
            .WithDescription("Filters combine with AND. Pass the response's `nextCursor` as `cursor` for the next page (null on the "
                + "last page). Bodies are never in the list; open one call for them. 400: invalid cursor or time range.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapGet("/{callId:guid}", GetCall)
            .WithName("GetCall")
            .WithSummary("Get one call")
            .WithDescription("Outcome, duration, error id and trace id. `requestPayload` / `responsePayload` (masked: tax numbers and "
                + "the connector's sensitive fields keep their last four characters) only with Integration.Payloads.View and only "
                + "when the connection's log level is Masked; `payloadsVisible` says whether the caller may see them.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        return app;
    }

    private static async Task<Results<Ok<CursorPage<CallDto>>, ProblemHttpResult>> ListCalls(
        [Description("Connection id.")] string? connectionId,
        [Description("Operation id, inbound event type, query name or `test`.")] string? operation,
        [Description("Sync, AsyncAttempt, InboundEvent, InboundQuery or Test.")] CallDirection? direction,
        [Description("Success, Rejected, Invalid, Disabled, NotConfigured, Unavailable, Timeout or Forbidden.")] CallOutcome? outcome,
        [Description("Calling machine client (e.g. sales-api) or partner id.")] string? caller,
        [Description("Correlation id of an async request.")] string? correlationId,
        [Description("Calls at or after this UTC time.")] DateTime? from,
        [Description("Calls before this UTC time.")] DateTime? to,
        [Description("The previous page's nextCursor; omit for the first page.")] string? cursor,
        [Description("Rows per page, 1-200. Default 50.")] int? pageSize,
        ListCallsQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var filter = new CallFilter(connectionId, operation, direction, outcome, caller, correlationId,
            from?.ToUniversalTime(), to?.ToUniversalTime());
        var result = await handler.Handle(new ListCallsQuery(filter, cursor, pageSize ?? 50), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<CallDetailsDto>, ProblemHttpResult>> GetCall(
        [Description("Call id.")] Guid callId, ClaimsPrincipal user, IPermissionChecker permissions, GetCallQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var payloads = permissions.GetPermissions(user).Contains(IntegrationPermissions.ViewPayloads);
        var result = await handler.Handle(callId, payloads, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToHttpProblem();
    }
}
