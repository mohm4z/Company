using BB.Domain;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.Errors;

namespace Integration.Domain.AsyncRequests;

/// <summary>Errors of async requests, built from the Integration catalog (<see cref="IntegrationErrorCodes"/>).</summary>
public static class AsyncRequestErrors
{
    public static Error NotFound(Guid requestId) => IntegrationErrorCodes.AsyncRequest.NotFound.ToError();

    public static Error WrongState(Guid requestId, AsyncRequestState state, string action, string allowed) =>
        IntegrationErrorCodes.AsyncRequest.State.Wrong.ToError() with { Message = $"The request is {state}; only {allowed} requests can be {action}." };
}
