namespace Integration.Domain.AsyncRequests;

/// <summary>
/// An operator's replay or cancel of an async request (INT_ASYNC_REQUEST_ACTIONS). Audited: the audit entry names who did
/// it, while the worker's own state changes of <see cref="AsyncRequest"/> are not audited (they are in the calls log).
/// </summary>
public sealed class AsyncRequestAction
{
    private AsyncRequestAction(Guid id, Guid requestId, string action, string fromState, DateTime atUtc)
    {
        Id = id;
        RequestId = requestId;
        Action = action;
        FromState = fromState;
        AtUtc = atUtc;
    }

    public const string Replay = "Replay";
    public const string Cancel = "Cancel";

    public Guid Id { get; private init; }

    public Guid RequestId { get; private init; }

    /// <summary><see cref="Replay"/> or <see cref="Cancel"/>.</summary>
    public string Action { get; private init; }

    public string FromState { get; private init; }

    public DateTime AtUtc { get; private init; }

    public static AsyncRequestAction Record(Guid requestId, string action, string fromState, DateTime atUtc) =>
        new(Guid.NewGuid(), requestId, action, fromState, atUtc);

#pragma warning disable CS8618 // Used by EF Core only.
    private AsyncRequestAction()
    {
    }
#pragma warning restore CS8618
}
