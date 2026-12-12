namespace Integration.Application.Features.Calls.Queries;

/// <summary>Reads of the calls log for the management API.</summary>
public interface ICallReadStore
{
    /// <summary>Up to <paramref name="take"/> rows after <paramref name="after"/>, newest first.</summary>
    Task<IReadOnlyList<CallDto>> ListAsync(CallFilter filter, CallCursor? after, int take, CancellationToken cancellationToken);

    Task<(CallDto Call, string? RequestPayload, string? ResponsePayload)?> GetAsync(Guid callId, CancellationToken cancellationToken);
}
