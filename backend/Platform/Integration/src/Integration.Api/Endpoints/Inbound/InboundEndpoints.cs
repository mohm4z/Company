using System.ComponentModel;
using System.Security.Claims;
using BB.Application.Paging;
using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Application.Features.Access;
using Integration.Application.Features.Inbound;
using Integration.Domain.InboundMessages.Enums;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Inbound;

/// <summary>
/// Inbound messages (docs/plans/INTEGRATION-PLAN.md §9, §11): partner webhooks the Gateway stored and the worker mapped.
/// <c>Failed</c> is the dead-letter state: an operator with <c>Integration.Messages.Replay</c> replays it (audited).
/// </summary>
public static class InboundEndpoints
{
    public static IEndpointRouteBuilder MapInboundEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integration/inbound").WithTags("Inbound messages");

        group.MapGet("/", ListInbound)
            .WithName("ListInboundMessages")
            .WithSummary("List inbound messages, newest first")
            .WithDescription("Filters combine with AND. Pass the response's `nextCursor` as `cursor` for the next page (null on the last page).")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapGet("/{receiptId:guid}", GetInbound)
            .WithName("GetInboundMessage")
            .WithSummary("Get one inbound message")
            .WithDescription("`body` (tax numbers, national ids and the connector's sensitive fields masked) only with Integration.Payloads.View.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(IntegrationPermissions.View, IntegrationPermissions.Manage);

        group.MapPost("/{receiptId:guid}/replay", ReplayInbound)
            .WithName("ReplayInboundMessage")
            .WithSummary("Replay a failed inbound message")
            .WithDescription("Only a Failed message: it becomes Received again and the worker maps it once more (same receipt). 409 in any other state.")
            .WithRequiredIdempotencyKey()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(IntegrationPermissions.Replay);

        return app;
    }

    private static async Task<Results<Ok<CursorPage<InboundMessageDto>>, ProblemHttpResult>> ListInbound(
        [Description("Partner id.")] string? partner,
        [Description("Event type, e.g. party-verification.revoked.")] string? eventType,
        [Description("Received, Processed or Failed.")] InboundMessageState? state,
        [Description("The partner's event id (X-Partner-Event-Id).")] string? eventId,
        [Description("The previous page's nextCursor; omit for the first page.")] string? cursor,
        [Description("Rows per page, 1-200. Default 50.")] int? pageSize,
        ClaimsPrincipal user,
        IPermissionChecker permissions,
        ListInboundMessagesQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(
            new ListInboundMessagesQuery(new InboundMessageFilter(partner, eventType, state, eventId), cursor, pageSize ?? 50), cancellationToken);
        if (result.IsFailure)
        {
            return result.ToHttpProblem();
        }

        var access = IntegrationPermissions.IntegrationAccessOf(permissions, user);
        return TypedResults.Ok(result.Value with { Items = [.. result.Value.Items.Select(m => IntegrationActions.For(m, access))] });
    }

    private static async Task<Results<Ok<InboundMessageDetailsDto>, ProblemHttpResult>> GetInbound(
        [Description("Receipt id.")] Guid receiptId, ClaimsPrincipal user, IPermissionChecker permissions, GetInboundMessageQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var access = IntegrationPermissions.IntegrationAccessOf(permissions, user);
        var result = await handler.Handle(receiptId, access.CanViewPayloads, cancellationToken);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value with { Message = IntegrationActions.For(result.Value.Message, access) })
            : result.ToHttpProblem();
    }

    private static async Task<Results<Ok<InboundMessageStateDto>, ProblemHttpResult>> ReplayInbound(
        [Description("Receipt id.")] Guid receiptId, ReplayInboundMessageCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(receiptId, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(new InboundMessageStateDto(receiptId, result.Value)) : result.ToHttpProblem();
    }
}

/// <summary>The state an operator's replay left the message in.</summary>
public sealed record InboundMessageStateDto(Guid ReceiptId, InboundMessageState State);
