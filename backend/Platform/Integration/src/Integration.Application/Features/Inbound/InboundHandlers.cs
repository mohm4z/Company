using System.ComponentModel.DataAnnotations;
using BB.Application.Paging;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Application.Features.Calls;
using Integration.Domain.InboundMessages;
using Integration.Domain.InboundMessages.Enums;

namespace Integration.Application.Features.Inbound;

/// <summary>A stored partner webhook (docs/plans/INTEGRATION-PLAN.md §9), without its body.</summary>
public sealed record InboundMessageDto(
    Guid ReceiptId,
    string PartnerId,
    string EventType,
    string EventId,
    InboundMessageState State,
    int Attempts,
    string? CapabilityId,
    string? LastErrorId,
    string? LastDetail,
    string? TraceId,
    DateTime ReceivedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? ProcessedAtUtc)
{
    /// <summary>What the caller may do with it: <c>replay</c>, <c>viewPayloads</c> (from their permissions and the state).</summary>
    [Required]
    public IReadOnlyList<string> Actions { get; init; } = [];
}

/// <summary>One message with its body (masked: tax numbers, national ids and the connector's sensitive fields) when the caller may see payloads.</summary>
public sealed record InboundMessageDetailsDto(InboundMessageDto Message, bool PayloadsVisible, string? Body);

public sealed record InboundMessageFilter(string? PartnerId, string? EventType, InboundMessageState? State, string? EventId);

public interface IInboundMessageReadStore
{
    Task<IReadOnlyList<InboundMessageDto>> ListAsync(InboundMessageFilter filter, CallCursor? after, int take, CancellationToken cancellationToken);

    /// <returns>The message and its body, masked.</returns>
    Task<(InboundMessageDto Message, string Body)?> GetAsync(Guid receiptId, CancellationToken cancellationToken);
}

public sealed record ListInboundMessagesQuery(InboundMessageFilter Filter, string? Cursor, int PageSize);

/// <summary><c>GET /integration/inbound</c>: newest first, keyset cursor on received time and receipt id.</summary>
public sealed class ListInboundMessagesQueryHandler(IInboundMessageReadStore store)
{
    public const int MaxPageSize = 200;

    public async Task<Result<CursorPage<InboundMessageDto>>> Handle(ListInboundMessagesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        CallCursor? after = null;
        if (!string.IsNullOrEmpty(query.Cursor))
        {
            after = CallCursor.TryDecode(query.Cursor);
            if (after is null)
            {
                return CallErrors.CursorInvalid;
            }
        }

        var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var rows = await store.ListAsync(query.Filter, after, size + 1, cancellationToken);
        var page = rows.Take(size).ToList();
        var next = rows.Count > size ? new CallCursor(page[^1].ReceivedAtUtc, page[^1].ReceiptId).Encode() : null;
        return new CursorPage<InboundMessageDto>(page, next, null);
    }
}

public sealed class GetInboundMessageQueryHandler(IInboundMessageReadStore store)
{
    public async Task<Result<InboundMessageDetailsDto>> Handle(Guid receiptId, bool payloadsVisible, CancellationToken cancellationToken)
    {
        var found = await store.GetAsync(receiptId, cancellationToken);
        return found is not { } row
            ? Result.Failure<InboundMessageDetailsDto>(InboundMessageErrors.NotFound(receiptId))
            : new InboundMessageDetailsDto(row.Message, payloadsVisible, payloadsVisible ? row.Body : null);
    }
}

/// <summary>
/// <c>POST /integration/inbound/{id}/replay</c> (docs/plans/INTEGRATION-PLAN.md §9 step 5): a <c>Failed</c> message goes back to
/// <c>Received</c> and the worker's inbound pump maps it again (same receipt). 409 in any other state. Audited.
/// </summary>
public sealed class ReplayInboundMessageCommandHandler(IInboundMessageRepository messages, IUnitOfWork unitOfWork, IClock clock)
{
    public async Task<Result<InboundMessageState>> Handle(Guid receiptId, CancellationToken cancellationToken)
    {
        var message = await messages.GetAsync(receiptId, cancellationToken);
        if (message is null)
        {
            return Result.Failure<InboundMessageState>(InboundMessageErrors.NotFound(receiptId));
        }

        var from = message.State;
        var replayed = message.Replay(clock.UtcNow);
        if (replayed.IsFailure)
        {
            return Result.Failure<InboundMessageState>([.. replayed.Errors]);
        }

        messages.AddAction(InboundMessageAction.Record(receiptId, InboundMessageAction.Replay, from.ToString(), clock.UtcNow));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return message.State;
    }
}
