using BB.Domain;

namespace BB.Messaging.Inbox;

/// <summary>
/// What a consumer's <c>HandleAsync</c> did with one event (docs/plans/ERROR-HANDLING-PLAN.md §7, Kafka row):
/// <list type="bullet">
/// <item><see cref="Handled"/> (<c>return true;</c>): applied; the base class saves it with the inbox row;</item>
/// <item><see cref="UnknownEventType"/> (<c>return false;</c>): not an event of this consumer, logged and skipped;</item>
/// <item>a failed <see cref="Result"/> (<c>return result;</c>, or <see cref="Refused"/>): the handler refused the event.
/// Nothing is saved. A refusal whose errors are all permanent (any kind but <c>Unavailable</c> / <c>Unexpected</c>: a
/// business rule, a missing record, a bad value) is logged with its code and sent to <c>.dlq</c> at once, without
/// retries; one with a transient error (a dependency did not answer) is retried like an exception.</item>
/// </list>
/// <c>bool</c> and <see cref="Result"/> convert implicitly, so a handler returns what its use case returned.
/// </summary>
public sealed class InboxHandling
{
    private InboxHandling(bool known, Result? refusal)
    {
        Known = known;
        Refusal = refusal;
    }

    /// <summary>The event was applied.</summary>
    public static InboxHandling Handled { get; } = new(known: true, refusal: null);

    /// <summary>The event type is not one this consumer handles.</summary>
    public static InboxHandling UnknownEventType { get; } = new(known: false, refusal: null);

    /// <summary>False when the event type is unknown to the consumer.</summary>
    public bool Known { get; }

    /// <summary>The failed result of a refused event; null when it was handled or unknown.</summary>
    public Result? Refusal { get; }

    /// <summary>True when the refusal has no error a retry could fix (see the class).</summary>
    public bool IsPermanentRefusal => Refusal is { IsFailure: true } refusal && refusal.Errors.All(e => !IsTransient(e.Type));

    /// <summary>The handler refused the event with <paramref name="failed"/> (see the class).</summary>
    public static InboxHandling Refused(Result failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return failed.IsFailure ? new InboxHandling(known: true, failed) : throw new ArgumentException("A refusal is a failed result.", nameof(failed));
    }

    public static implicit operator InboxHandling(bool known) => known ? Handled : UnknownEventType;

    public static implicit operator InboxHandling(Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsSuccess ? Handled : Refused(result);
    }

    /// <summary>Kinds a retry may cure: the dependency was away, or something unexpected happened.</summary>
    internal static bool IsTransient(ErrorType kind) => kind is ErrorType.Unavailable or ErrorType.Unexpected;
}

/// <summary>A handler's refusal, carried from <c>ProcessAsync</c> (nothing saved) to the delivery's failure handling.</summary>
internal sealed class InboxRefusalException(Result refusal)
    : Exception("The handler refused the event: " + string.Join(", ", refusal.Errors.Select(e => e.Code)))
{
    public Result Refusal { get; } = refusal;
}
