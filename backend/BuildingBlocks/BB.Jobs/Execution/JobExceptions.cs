using Hangfire.Common;

namespace BB.Jobs.Execution;

/// <summary>
/// Thrown by a job for a failure whose message is safe to show operators (no secrets, no internal details). Any other
/// exception is shown only by its type and error id; its message stays in the logs.
/// </summary>
public class JobFailedException : Exception
{
    public JobFailedException(string safeMessage)
        : base(safeMessage)
    {
    }

    public JobFailedException(string safeMessage, Exception innerException)
        : base(safeMessage, innerException)
    {
    }
}

/// <summary>
/// The run names a definition this worker does not have (removed, or a newer worker queued it during a rolling
/// upgrade). Not retried (§12 "Rolling upgrade").
/// </summary>
public sealed class UnknownJobDefinitionException(string definitionId)
    : Exception($"This worker has no job definition '{definitionId}'.")
{
    public string DefinitionId { get; } = definitionId;
}

/// <summary>The run's input does not fit its definition's input type, or breaks its validation rules. Not retried.</summary>
public sealed class JobInputException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>The run did not finish within its definition's <c>Timeout</c>; its token was cancelled. Retried like any failure.</summary>
public sealed class JobTimeoutException(string definitionId, TimeSpan timeout, Exception? innerException = null)
    : Exception($"The run of '{definitionId}' did not finish within its timeout of {Describe(timeout)}.", innerException)
{
    private static string Describe(TimeSpan timeout) =>
        timeout.TotalMinutes >= 1 ? $"{timeout.TotalMinutes:0.#} min" : $"{timeout.TotalSeconds:0.#} s";
}

/// <summary>
/// What operators may see of a failure (docs/plans/BACKGROUND-JOBS-PLAN.md §11): BB.Jobs' own failures and
/// <see cref="JobFailedException"/> by their message, anything else by its type only, with the error id that leads to the
/// full details in the logs.
/// </summary>
internal static class JobErrorMessages
{
    public static string Sanitize(Exception exception) => exception switch
    {
        JobFailedException or UnknownJobDefinitionException or JobInputException or JobTimeoutException => exception.Message,
        JobLoadException => "The job could not be loaded by this worker (unknown type or method).",
        _ => $"The job failed with {exception.GetType().Name}; the details are in the logs under the error id.",
    };
}
