namespace Workflow.Application.Ports;

/// <summary>One kind of background work of the service, and how often it is meant to run.</summary>
/// <param name="Name">The name the round is started by.</param>
/// <param name="EverySeconds">How often the round is meant to run.</param>
/// <param name="Summary">What the round does.</param>
public sealed record BackgroundRound(string Name, int EverySeconds, string Summary);

public sealed record RoundResult(int Handled, string Outcome);

/// <summary>
/// The background work of the service, cut into rounds that anything may start: the worker inside each pod today, a
/// scheduler of another service (Hangfire) tomorrow. Who starts a round is the only thing that changes; what a round
/// does stays here. A round is safe to start on several pods at once and to start again after a failure: every item
/// it handles is claimed first with a lease and handled in its own unit of work.
/// </summary>
public interface IBackgroundRounds
{
    /// <summary>The rounds of the service.</summary>
    IReadOnlyList<BackgroundRound> Rounds { get; }

    /// <summary>Runs one round now. Answers how many items it handled, or null when no round has this name.</summary>
    Task<int?> RunAsync(string name, CancellationToken cancellationToken);

    Task<RoundResult?> RunDetailedAsync(string name, CancellationToken cancellationToken);
}
