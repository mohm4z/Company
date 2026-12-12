using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;

namespace Workflow.Domain.Tests.Engine;

/// <summary>Who gets the next task of a push queue: the strategy is a pure choice among the people and their loads.</summary>
public sealed class DistributionTests
{
    private static readonly Guid Ali = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid Badr = Guid.Parse("b0000000-0000-0000-0000-000000000002");
    private static readonly Guid Carim = Guid.Parse("c0000000-0000-0000-0000-000000000003");
    private static readonly DateTime Noon = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Round_robin_takes_who_waited_longest_and_someone_new_first()
    {
        var loads = new Dictionary<Guid, QueueLoad>
        {
            [Ali] = new(3, Noon.AddMinutes(-10)),
            [Badr] = new(0, Noon.AddMinutes(-30)),
        };

        Assert.Equal(Carim, Distribution.Choose(QueueDistribution.RoundRobin, [Ali, Badr, Carim], loads, null));
        Assert.Equal(Badr, Distribution.Choose(QueueDistribution.RoundRobin, [Ali, Badr], loads, null));
    }

    [Fact]
    public void Shortest_queue_takes_who_holds_the_fewest_then_who_waited_longest()
    {
        var loads = new Dictionary<Guid, QueueLoad>
        {
            [Ali] = new(1, Noon.AddMinutes(-30)),
            [Badr] = new(1, Noon.AddMinutes(-10)),
            [Carim] = new(2, Noon.AddMinutes(-60)),
        };

        Assert.Equal(Ali, Distribution.Choose(QueueDistribution.ShortestQueue, [Carim, Badr, Ali], loads, null));
    }

    [Fact]
    public void A_person_who_holds_as_many_as_the_queue_allows_is_left_out()
    {
        var loads = new Dictionary<Guid, QueueLoad> { [Ali] = new(2, null), [Badr] = new(2, Noon), [Carim] = new(1, Noon) };

        Assert.Equal(Carim, Distribution.Choose(QueueDistribution.RoundRobin, [Ali, Badr, Carim], loads, 2));
        Assert.Null(Distribution.Choose(QueueDistribution.ShortestQueue, [Ali, Badr], loads, 2));
    }

    [Fact]
    public void Equal_people_are_taken_by_the_lowest_id_and_nobody_gives_nobody()
    {
        var none = new Dictionary<Guid, QueueLoad>();

        Assert.Equal(Ali, Distribution.Choose(QueueDistribution.ShortestQueue, [Carim, Ali, Badr, Ali], none, 5));
        Assert.Null(Distribution.Choose(QueueDistribution.RoundRobin, [], none, 5));
    }
}
