namespace Integration.Contracts.Messaging;

/// <summary>
/// The final state of one async request, on the caller's results topic (<see cref="Topics.ResultsFor"/>,
/// docs/plans/INTEGRATION-PLAN.md §8), written by Integration.Worker through Integration's outbox. Key = the request's ordering
/// key (or its id).
/// </summary>
/// <param name="RequestId">The request id the caller got from <c>EnqueueAsync</c>.</param>
/// <param name="Outcome">One of <see cref="AsyncOutcomes"/>.</param>
/// <param name="Payload">The operation's result message as protobuf JSON; only for <see cref="AsyncOutcomes.Succeeded"/>.</param>
/// <param name="ErrorId">The error id of the last failure (logs, calls log); null for <see cref="AsyncOutcomes.Succeeded"/>.</param>
/// <param name="RejectionCode">The vendor's reason code for <see cref="AsyncOutcomes.Rejected"/>.</param>
/// <param name="Detail">What went wrong, for logs and operators (no personal data).</param>
/// <param name="Attempts">Vendor attempts made for the request.</param>
public sealed record IntegrationResultMessage(
    Guid RequestId,
    string OperationId,
    string Caller,
    string? CorrelationId,
    string Outcome,
    string? Payload,
    string? ErrorId,
    string? RejectionCode,
    string? Detail,
    int Attempts,
    DateTime CompletedAtUtc);

/// <summary>Outcomes of an async request in <see cref="IntegrationResultMessage.Outcome"/>.</summary>
public static class AsyncOutcomes
{
    public const string Succeeded = "Succeeded";

    /// <summary>The vendor refused the request for a business reason (not retried).</summary>
    public const string Rejected = "Rejected";

    /// <summary>A permanent failure, or the last attempt failed. An operator may still replay it (a second result follows).</summary>
    public const string Failed = "Failed";

    /// <summary>An operator cancelled it before it succeeded.</summary>
    public const string Cancelled = "Cancelled";
}
