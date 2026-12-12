using Workflow.TestSupport;

namespace Workflow.Domain.Tests;

/// <summary>
/// The clock a Workflow test reads "now" from (docs/plans/WORKFLOW-PLAN.md §9.1). It is checked here, in the lowest test
/// project, because every test of time stands on it.
/// </summary>
public class ManualTimeTests
{
    private static readonly DateTimeOffset Start = new(2030, 1, 6, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void It_shows_its_start_until_the_test_moves_it()
    {
        TimeProvider time = new ManualTime(Start);

        Assert.Equal(Start, time.GetUtcNow());
        Assert.Equal(Start, time.GetUtcNow());
    }

    [Fact]
    public void Advance_moves_it_forward_by_what_it_is_given()
    {
        var time = new ManualTime(Start);

        time.Advance(TimeSpan.FromMinutes(90));
        time.Advance(TimeSpan.Zero);
        time.Advance(TimeSpan.FromTicks(1));

        Assert.Equal(Start.AddMinutes(90).AddTicks(1), time.GetUtcNow());
    }

    [Fact]
    public void Advance_never_moves_it_back()
    {
        var time = new ManualTime(Start);

        Assert.Throws<ArgumentOutOfRangeException>(() => time.Advance(TimeSpan.FromTicks(-1)));
        Assert.Equal(Start, time.GetUtcNow());
    }

    [Fact]
    public void SetUtcNow_puts_it_at_an_instant_later_or_earlier()
    {
        var time = new ManualTime(Start);

        time.SetUtcNow(Start.AddDays(30));
        Assert.Equal(Start.AddDays(30), time.GetUtcNow());

        time.SetUtcNow(Start.AddHours(-1));
        Assert.Equal(Start.AddHours(-1), time.GetUtcNow());

        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(Start, time.GetUtcNow());
    }

    [Fact]
    public void An_instant_written_with_an_offset_is_shown_in_UTC()
    {
        var time = new ManualTime(new DateTimeOffset(2030, 1, 6, 12, 0, 0, TimeSpan.FromHours(3)));

        Assert.Equal(Start, time.GetUtcNow());
        Assert.Equal(TimeSpan.Zero, time.GetUtcNow().Offset);

        time.SetUtcNow(new DateTimeOffset(2030, 1, 6, 7, 30, 0, TimeSpan.FromHours(-2)));
        Assert.Equal(TimeSpan.Zero, time.GetUtcNow().Offset);
        Assert.Equal(Start.AddMinutes(30), time.GetUtcNow());
    }
}
