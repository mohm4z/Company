namespace Workflow.Application.Ports;

/// <summary>One kind of background work of the service, and how often it is meant to run.</summary>
/// <param name="Name">The name the round is started by.</param>
/// <param name="EverySeconds">How often the round is meant to run.</param>
/// <param name="Summary">What the round does.</param>
public sealed record BackgroundRound(string Name, int EverySeconds, string Summary);

/// <summary>How a round ended.</summary>
public enum RoundResult
{
    /// <summary>The round looked at everything it took.</summary>
    Completed,

    /// <summary>The round ran out of its time: what it took and did not reach waits for the next round.</summary>
    Partial,

    /// <summary>The round did not run here: another pod runs it now, or ran it a moment ago.</summary>
    Deferred,
}

/// <summary>What one run of a round did.</summary>
/// <param name="Result">How it ended.</param>
/// <param name="Handled">How many items it handled.</param>
/// <param name="Left">How many items it had in hand and did not reach; none unless the result is <see cref="RoundResult.Partial"/>.</param>
public sealed record RoundOutcome(RoundResult Result, int Handled, int Left = 0);

/// <summary>
/// The background work of the service, cut into rounds that anything may start: the worker inside each pod today, a
/// scheduler of another service (Hangfire) tomorrow. Who starts a round is the only thing that changes; what a round
/// does stays here. A round is safe to start on several pods at once and to start again after a failure: every item
/// it handles is claimed first with a lease and handled in its own unit of work. A round is bounded: it takes a
/// batch, stops taking new items when its time is spent, and says so.
/// </summary>
public interface IBackgroundRounds
{
    /// <summary>The rounds of the service.</summary>
    IReadOnlyList<BackgroundRound> Rounds { get; }

    /// <summary>
    /// Runs one round now. Answers what it did: completed, stopped with work left, or not run here because another
    /// pod has it. Null when no round has this name.
    /// </summary>
    Task<RoundOutcome?> RunAsync(string name, CancellationToken cancellationToken);
}
