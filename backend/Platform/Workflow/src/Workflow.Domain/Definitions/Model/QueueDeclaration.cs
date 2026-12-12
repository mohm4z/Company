using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Model;

/// <summary>How the tasks of a queue reach people (docs/plans/WORKFLOW-PLAN.md §3.1): offered (<see cref="Pull"/>) or distributed (the two push strategies).</summary>
public enum QueueDistribution
{
    Pull,
    RoundRobin,
    ShortestQueue,
}

/// <summary>One queue of a definition as it is written. A queue belongs to its definition key.</summary>
public sealed record QueueDeclaration
{
    public required string Code { get; init; }

    public required BilingualText Name { get; init; }

    /// <summary>Who works the queue.</summary>
    public required ActorRule Audience { get; init; }

    public QueueDistribution? Distribution { get; init; }

    /// <summary>The tasks one person may hold in this queue; not written = no limit.</summary>
    public int? CapacityPerPerson { get; init; }

    /// <summary>How long a held task waits for an absent holder before it returns; not written = it never returns for absence.</summary>
    public DurationSpec? ReturnAfterAbsence { get; init; }

    /// <summary><see cref="Distribution"/>, <c>pull</c> when not written.</summary>
    public QueueDistribution EffectiveDistribution => Distribution ?? QueueDistribution.Pull;

    /// <summary>True for a push queue: its tasks are distributed (<c>roundRobin</c>, <c>shortestQueue</c>), not offered.</summary>
    public bool IsPush => EffectiveDistribution != QueueDistribution.Pull;
}

/// <summary>One entry of a reason list: a code and its name.</summary>
public sealed record Reason(string Code, BilingualText Name);
