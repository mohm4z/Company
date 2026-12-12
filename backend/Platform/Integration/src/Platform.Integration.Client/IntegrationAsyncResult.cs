using Integration.Contracts.Messaging;

namespace Platform.Integration.Client;

/// <summary>How an async request ended (docs/plans/INTEGRATION-PLAN.md §8).</summary>
public enum AsyncOutcome
{
    Succeeded = 1,

    /// <summary>The vendor refused it for a business reason (<see cref="IntegrationAsyncResult{T}.RejectionCode"/>).</summary>
    Rejected = 2,

    /// <summary>A permanent failure, or the last attempt failed. An operator may replay it: a later result may follow.</summary>
    Failed = 3,

    /// <summary>An operator cancelled it.</summary>
    Cancelled = 4,
}

/// <summary>
/// The result of one async request, handed to the caller's <see cref="IIntegrationResultHandler{TResult}"/>. Results are
/// de-duplicated per message; a replayed request sends a new result with the same <see cref="RequestId"/>.
/// </summary>
public sealed record IntegrationAsyncResult<TResult>(
    Guid RequestId,
    string OperationId,
    string? CorrelationId,
    AsyncOutcome Outcome,
    TResult? Value,
    string? ErrorId,
    string? RejectionCode,
    string? Detail,
    int Attempts,
    DateTime CompletedAtUtc)
    where TResult : class
{
    public bool IsSuccess => Outcome == AsyncOutcome.Succeeded && Value is not null;

    internal static AsyncOutcome Parse(string outcome) => outcome switch
    {
        AsyncOutcomes.Succeeded => AsyncOutcome.Succeeded,
        AsyncOutcomes.Rejected => AsyncOutcome.Rejected,
        AsyncOutcomes.Cancelled => AsyncOutcome.Cancelled,
        _ => AsyncOutcome.Failed,
    };
}

/// <summary>
/// Handles the results of one async operation in the calling service (register with
/// <c>AddIntegrationResultHandler&lt;THandler&gt;(operationId)</c>). Runs inside the results consumer's transaction: change
/// tracked entities and do NOT call SaveChanges (the consumer saves them with its inbox row, once per message).
/// </summary>
public interface IIntegrationResultHandler<TResult>
    where TResult : class
{
    Task HandleAsync(IntegrationAsyncResult<TResult> result, CancellationToken cancellationToken);

    /// <summary>After the save committed (cache invalidation and the like). Keep it to work that does not throw.</summary>
    Task AfterSaveAsync(IntegrationAsyncResult<TResult> result, CancellationToken cancellationToken) => Task.CompletedTask;
}
