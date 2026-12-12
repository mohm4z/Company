namespace Integration.Contracts.Operations;

/// <summary>How a capability operation runs (docs/plans/INTEGRATION-PLAN.md D3), fixed in the contract.</summary>
public enum OperationMode
{
    /// <summary>gRPC request/response: the caller waits for the answer and stops when it is not <c>Success</c>.</summary>
    Sync = 1,

    /// <summary>Outbox → <c>integration.requests.v1</c> → Integration.Worker; the result comes back as an event.</summary>
    Async = 2,
}
