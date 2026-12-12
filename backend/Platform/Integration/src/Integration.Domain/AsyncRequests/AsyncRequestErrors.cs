using BB.Domain;
using Integration.Domain.AsyncRequests.Enums;

namespace Integration.Domain.AsyncRequests;

public static class AsyncRequestErrors
{
    public const string WrongStateCode = "AsyncRequest.State.Wrong";

    public static Error NotFound(Guid requestId) =>
        Error.NotFound("AsyncRequest.NotFound", $"Async request '{requestId}' was not found.");

    public static Error WrongState(Guid requestId, AsyncRequestState state, string action, string allowed) =>
        Error.Conflict(WrongStateCode, $"Async request '{requestId}' is {state}; only {allowed} requests can be {action}.");
}
