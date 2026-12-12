using System.Linq.Expressions;
using System.Reflection;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.AsyncRequests.Queries;
using Integration.Application.Features.Calls;
using Integration.Contracts.Operations;
using Integration.Domain.AsyncRequests;
using Integration.Domain.Calls.Enums;
using Integration.Infrastructure.Invocation;
using Microsoft.EntityFrameworkCore;

namespace Integration.Infrastructure.Persistence.ReadModels;

internal sealed class AsyncRequestReadStore(IntegrationDbContext db) : IAsyncRequestReadStore
{
    private static readonly Expression<Func<AsyncRequest, AsyncRequestDto>> ToDto = r => new AsyncRequestDto(
        r.Id, r.OperationId, r.Caller, r.CorrelationId, r.OrderingKey, r.State, r.Attempts, r.NextAttemptAtUtc, r.ConnectionId,
        r.LastOutcome, r.LastErrorId, r.LastDetail, r.RejectionCode, r.CreatedAtUtc, r.UpdatedAtUtc, r.CompletedAtUtc);

    public async Task<IReadOnlyList<AsyncRequestDto>> ListAsync(AsyncRequestFilter filter, CallCursor? after, int take, CancellationToken cancellationToken)
    {
        var rows = db.AsyncRequests.AsNoTracking();
        if (filter.State is { } state)
        {
            rows = rows.Where(r => r.State == state);
        }

        if (filter.OperationId is { Length: > 0 } operation)
        {
            rows = rows.Where(r => r.OperationId == operation);
        }

        if (filter.Caller is { Length: > 0 } caller)
        {
            rows = rows.Where(r => r.Caller == caller);
        }

        if (filter.CorrelationId is { Length: > 0 } correlation)
        {
            rows = rows.Where(r => r.CorrelationId == correlation);
        }

        if (after is not null)
        {
            var at = after.AtUtc;
            var id = after.CallId;
            rows = rows.Where(r => r.CreatedAtUtc < at || (r.CreatedAtUtc == at && r.Id.CompareTo(id) < 0));
        }

        return await rows.OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.Id).Take(take).Select(ToDto).ToListAsync(cancellationToken);
    }

    public async Task<(AsyncRequestDto Request, string Payload, string? Result, IReadOnlyList<CallDto> Attempts)?> GetAsync(
        Guid requestId, CancellationToken cancellationToken)
    {
        var row = await db.AsyncRequests.AsNoTracking().Where(r => r.Id == requestId)
            .Select(r => new { Dto = new AsyncRequestDto(
                r.Id, r.OperationId, r.Caller, r.CorrelationId, r.OrderingKey, r.State, r.Attempts, r.NextAttemptAtUtc, r.ConnectionId,
                r.LastOutcome, r.LastErrorId, r.LastDetail, r.RejectionCode, r.CreatedAtUtc, r.UpdatedAtUtc, r.CompletedAtUtc), r.PayloadJson, r.ResultJson })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var key = requestId.ToString();
        var attempts = await db.Calls.AsNoTracking()
            .Where(c => c.RequestId == key && c.Direction == CallDirection.AsyncAttempt)
            .OrderBy(c => c.AtUtc)
            .Select(c => new CallDto(
                c.Id, c.Direction, c.Operation, c.ConnectionId, c.Caller, c.Outcome, c.VendorStatus, c.DurationMs, c.Attempt,
                c.RequestId, c.CorrelationId, c.ErrorId, c.TraceId, c.Detail, c.AtUtc))
            .ToListAsync(cancellationToken);
        return (row.Dto, Masked(row.Dto.OperationId, row.PayloadJson), row.ResultJson, attempts);
    }

    /// <summary>The stored payload with tax numbers and national ids masked, as in the calls log.</summary>
    private static string Masked(string operationId, string payload)
    {
        if (IntegrationOperations.Find(operationId)?.RequestType is not { } type
            || type.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not MessageDescriptor descriptor)
        {
            return "(not a contract message)";
        }

        try
        {
            return PayloadMasker.Mask(JsonParser.Default.Parse(payload, descriptor), []) ?? string.Empty;
        }
        catch (Exception exception) when (exception is InvalidProtocolBufferException or InvalidJsonException)
        {
            return "(unreadable payload)";
        }
    }
}
