using Workflow.Domain.Definitions.Model;

namespace Workflow.Domain.Engine;

/// <summary>What a person has of a queue: the tasks they hold now, and when one was last given to them.</summary>
public readonly record struct QueueLoad(int Held, DateTime? LastAllocatedAt);

/// <summary>Who gets the next task of a push queue. Pure: the same people and loads give the same person.</summary>
public static class Distribution
{
    /// <summary>The name a queue's loads are kept under: a queue belongs to its definition key.</summary>
    public static string QueueKey(Guid definitionId, string queueCode) => definitionId + "|" + queueCode;

    /// <summary>
    /// The person a strategy picks among the candidates, leaving out those who hold as many tasks as the queue
    /// allows; null when nobody is free. Round robin: who waited longest since their last task, someone who never
    /// had one first. Shortest queue: who holds the fewest, then the same order. Ties go to the lowest id.
    /// </summary>
    public static Guid? Choose(
        QueueDistribution strategy,
        IEnumerable<Guid> candidates,
        IReadOnlyDictionary<Guid, QueueLoad> loads,
        int? capacityPerPerson)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(loads);
        var free = candidates
            .Distinct()
            .Select(person => (Person: person, Load: loads.GetValueOrDefault(person)))
            .Where(entry => capacityPerPerson is not { } limit || entry.Load.Held < limit);
        var ordered = strategy == QueueDistribution.ShortestQueue
            ? free.OrderBy(entry => entry.Load.Held).ThenBy(entry => entry.Load.LastAllocatedAt ?? DateTime.MinValue)
            : free.OrderBy(entry => entry.Load.LastAllocatedAt ?? DateTime.MinValue);
        return ordered.ThenBy(entry => entry.Person).Select(entry => (Guid?)entry.Person).FirstOrDefault();
    }
}
