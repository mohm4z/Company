using BB.Domain;
using BB.Domain.Errors;
using BB.Jobs.Errors;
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

    /// <summary>
    /// The failed result of the use case the job called (docs/plans/ERROR-HANDLING-PLAN.md §7, jobs row): the run records
    /// its code (the first error's) and shows its errors' English messages with their codes.
    /// </summary>
    public JobFailedException(Result failed)
        : base(JobErrorMessages.Describe(ErrorsOf(failed)))
    {
        Errors = failed.Errors;
    }

    /// <summary>The errors of the failed result, when the job failed with one; empty otherwise.</summary>
    public IReadOnlyList<Error> Errors { get; } = [];

    private static IReadOnlyList<Error> ErrorsOf(Result failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return failed.IsFailure ? failed.Errors : throw new ArgumentException("A job fails with a failed result only.", nameof(failed));
    }
}

/// <summary><c>await useCase.Handle(...)</c> in a job: a failed result ends the attempt with its code on the run.</summary>
public static class JobResultExtensions
{
    /// <summary>Throws <see cref="JobFailedException"/> with <paramref name="result"/>'s errors when it failed.</summary>
    public static void ThrowIfFailed(this Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsFailure)
        {
            throw new JobFailedException(result);
        }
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

/// <summary>
/// The run's input does not fit its definition's input type, or breaks its validation rules. Not retried. The run records
/// <c>VAL-JOB-0001</c>, or the first code of the use case's errors when it was made from them.
/// </summary>
public sealed class JobInputException : Exception
{
    public JobInputException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <summary>The use case refused the input (a purge's days out of range): its errors' messages, fields and codes.</summary>
    public JobInputException(IReadOnlyList<Error> errors)
        : base(JobErrorMessages.Describe(errors))
    {
        ArgumentNullException.ThrowIfNull(errors);
        Errors = errors.Count > 0 ? errors : throw new ArgumentException("An input refusal has at least one error.", nameof(errors));
    }

    /// <summary>The use case's errors, when the refusal was made from them; empty otherwise.</summary>
    public IReadOnlyList<Error> Errors { get; } = [];
}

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
    /// <summary>What operators read of a use case's errors: <c>Field: message (code)</c> each, English, safe.</summary>
    public static string Describe(IReadOnlyList<Error> errors) =>
        string.Join(" ", errors.Select(error => error.Field is { } field ? $"{field}: {error.Message} ({error.Code})" : $"{error.Message} ({error.Code})"));

    /// <summary>
    /// The error code a failed attempt records (docs/plans/ERROR-HANDLING-PLAN.md §7): the first code of a use case's
    /// errors (<see cref="JobFailedException.Errors"/>, <see cref="JobInputException.Errors"/>), <c>VAL-JOB-0001</c> for
    /// an input BB.Jobs refused, <c>BUS-JOB-0002</c> for a definition this worker does not have, and <c>SYS-PLT-0001</c>
    /// for anything else (an unexpected exception, a timeout), always with the attempt's error id.
    /// </summary>
    public static string CodeOf(Exception exception) => exception switch
    {
        JobFailedException { Errors: [var first, ..] } => first.Code,
        JobInputException { Errors: [var first, ..] } => first.Code,
        JobInputException => JobErrorCodes.Run.Input.Invalid.Code,
        UnknownJobDefinitionException => JobErrorCodes.Definition.NotFound.Code,
        _ => PlatformErrorCodes.Unexpected.Code,
    };

    public static string Sanitize(Exception exception) => exception switch
    {
        JobFailedException or UnknownJobDefinitionException or JobInputException or JobTimeoutException => exception.Message,
        JobLoadException => "The job could not be loaded by this worker (unknown type or method).",
        _ => $"The job failed with {exception.GetType().Name}; the details are in the logs under the error id.",
    };
}
