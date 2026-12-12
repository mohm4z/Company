using BB.Domain;

namespace Integration.Application.Features.Calls.Queries.GetCall;

/// <summary>One call; the masked bodies only for a caller allowed to see payloads (§11, §14).</summary>
public sealed class GetCallQueryHandler(ICallReadStore store)
{
    public async Task<Result<CallDetailsDto>> Handle(Guid callId, bool includePayloads, CancellationToken cancellationToken)
    {
        var row = await store.GetAsync(callId, cancellationToken);
        if (row is not { } found)
        {
            return CallErrors.NotFound(callId);
        }

        return includePayloads
            ? new CallDetailsDto(found.Call, true, found.RequestPayload, found.ResponsePayload)
            : new CallDetailsDto(found.Call, false, null, null);
    }
}
