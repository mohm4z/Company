using Workflow.Domain.Administration;

namespace Workflow.Domain.Tests.Administration;

/// <summary>Working time: counted on the calendar's own clock, over nights, weekends and holidays, forward and back.</summary>
public sealed class WorkCalendarTests
{
    private static readonly TimeZoneInfo Riyadh = TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh");

    [Fact]
    public void Time_inside_working_hours_is_plain_time()
    {
        Assert.Equal(At(2026, 12, 13, 11), Office().Add(At(2026, 12, 13, 9), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void Time_goes_over_the_break_and_the_night()
    {
        // Sunday from 09:00: three hours before the break, four after it, the eighth on Monday morning.
        Assert.Equal(At(2026, 12, 14, 9), Office().Add(At(2026, 12, 13, 9), TimeSpan.FromHours(8)));
    }

    [Fact]
    public void Time_goes_over_the_weekend()
    {
        Assert.Equal(At(2026, 12, 20, 9), Office().Add(At(2026, 12, 17, 16), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void A_holiday_has_no_working_time_and_a_special_day_has_its_own()
    {
        var calendar = Office(
            (new DateOnly(2026, 12, 14), []),
            (new DateOnly(2026, 12, 18), [new WorkInterval(TimeSpan.FromHours(10), TimeSpan.FromHours(12))]));

        Assert.Equal(At(2026, 12, 15, 9), calendar.Add(At(2026, 12, 13, 16), TimeSpan.FromHours(2)));
        // Friday is a day off in the week, and a working day of two hours on this date.
        Assert.Equal(At(2026, 12, 18, 11), calendar.Add(At(2026, 12, 17, 16), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void No_time_at_all_is_the_next_working_moment()
    {
        Assert.Equal(At(2026, 12, 20, 8), Office().Add(At(2026, 12, 18, 10), TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 13, 10), Office().Add(At(2026, 12, 13, 10), TimeSpan.Zero));
    }

    [Fact]
    public void Negative_time_is_counted_back()
    {
        Assert.Equal(At(2026, 12, 13, 16), Office().Add(At(2026, 12, 14, 9), TimeSpan.FromHours(-2)));
        Assert.Equal(At(2026, 12, 17, 15), Office().Add(At(2026, 12, 20, 8), TimeSpan.FromHours(-2)));
    }

    [Fact]
    public void The_time_between_two_moments_counts_working_hours_only()
    {
        Assert.Equal(TimeSpan.FromHours(2), Office().Between(At(2026, 12, 17, 16), At(2026, 12, 20, 9)));
        Assert.Equal(TimeSpan.Zero, Office().Between(At(2026, 12, 18, 9), At(2026, 12, 19, 9)));
        Assert.Equal(TimeSpan.Zero, Office().Between(At(2026, 12, 14, 9), At(2026, 12, 13, 9)));
    }

    [Fact]
    public void What_is_counted_forward_is_the_same_time_between()
    {
        var calendar = Office();
        var from = At(2026, 12, 13, 15);
        var due = calendar.Add(from, TimeSpan.FromHours(30))!.Value;

        Assert.Equal(TimeSpan.FromHours(30), calendar.Between(from, due));
        Assert.Equal(calendar.Add(from, TimeSpan.Zero), calendar.Add(due, TimeSpan.FromHours(-30)));
    }

    [Fact]
    public void A_day_keeps_its_written_hours_when_the_clocks_change()
    {
        // Berlin moves its clocks forward in the night to Sunday 29 March 2026.
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var everyDay = Enum.GetValues<DayOfWeek>().ToDictionary(
            day => day, IReadOnlyList<WorkInterval> (_) => [new WorkInterval(TimeSpan.FromHours(8), TimeSpan.FromHours(16))]);
        var calendar = new WorkCalendar(berlin, everyDay);

        // Saturday 15:00 in Berlin is 14:00 UTC; Sunday 09:00 in Berlin is 07:00 UTC.
        Assert.Equal(Utc(2026, 3, 29, 7), calendar.Add(Utc(2026, 3, 28, 14), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void The_calendar_that_always_works_counts_every_hour()
    {
        Assert.Equal(Utc(2026, 12, 20, 3), WorkCalendar.Always.Add(Utc(2026, 12, 18, 3), TimeSpan.FromDays(2)));
        Assert.Equal(TimeSpan.FromDays(2), WorkCalendar.Always.Between(Utc(2026, 12, 18, 3), Utc(2026, 12, 20, 3)));
    }

    [Fact]
    public void A_working_day_is_the_same_time_on_the_next_working_day_and_24_hours_are_three_days()
    {
        // Sunday at opening, eight working hours a day.
        Assert.Equal(At(2026, 12, 14, 8), Office().Add(At(2026, 12, 13, 8), 1, TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 15, 17), Office().Add(At(2026, 12, 13, 8), TimeSpan.FromHours(24)));

        // Days first, then working time: one day and two hours from Thursday 10:00 is Sunday at noon.
        Assert.Equal(At(2026, 12, 20, 10), Office().Add(At(2026, 12, 17, 10), 1, TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 20, 12), Office().Add(At(2026, 12, 17, 10), 1, TimeSpan.FromHours(2)));

        // The last moment of a day is a working moment: a day later is the close of the next day.
        Assert.Equal(At(2026, 12, 14, 17), Office().Add(At(2026, 12, 13, 17), 1, TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 15, 9), Office().Add(At(2026, 12, 13, 17), 1, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Working_days_are_counted_from_the_next_opening_and_skip_days_off()
    {
        // Friday is a day off: the day begins on Sunday at opening and ends on Monday at opening.
        Assert.Equal(At(2026, 12, 21, 8), Office().Add(At(2026, 12, 18, 10), 1, TimeSpan.Zero));

        // A holiday on Monday is no working day.
        var holiday = Office((new DateOnly(2026, 12, 14), []));
        Assert.Equal(At(2026, 12, 15, 9), holiday.Add(At(2026, 12, 13, 9), 1, TimeSpan.Zero));

        // A short Friday does not work at 16:00: the day ends at the next opening.
        var shortDay = Office((new DateOnly(2026, 12, 18), [new WorkInterval(TimeSpan.FromHours(10), TimeSpan.FromHours(12))]));
        Assert.Equal(At(2026, 12, 20, 8), shortDay.Add(At(2026, 12, 17, 16), 1, TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 18, 11), shortDay.Add(At(2026, 12, 17, 11), 1, TimeSpan.Zero));
    }

    [Fact]
    public void Working_days_are_counted_back()
    {
        Assert.Equal(At(2026, 12, 13, 9), Office().Add(At(2026, 12, 14, 9), -1, TimeSpan.Zero));
        // Sunday at opening, one day back, is Thursday at opening; from Saturday it is counted from Thursday's close.
        Assert.Equal(At(2026, 12, 17, 8), Office().Add(At(2026, 12, 20, 8), -1, TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 16, 17), Office().Add(At(2026, 12, 19, 10), -1, TimeSpan.Zero));
        Assert.Equal(At(2026, 12, 16, 15), Office().Add(At(2026, 12, 19, 10), -1, TimeSpan.FromHours(-2)));
        Assert.Throws<ArgumentException>(() => Office().Add(At(2026, 12, 14, 9), -1, TimeSpan.FromHours(2)));
    }

    [Fact]
    public void On_the_calendar_that_always_works_a_day_is_24_hours()
    {
        Assert.Equal(Utc(2026, 12, 20, 3), WorkCalendar.Always.Add(Utc(2026, 12, 18, 3), 2, TimeSpan.Zero));
        Assert.Equal(Utc(2026, 12, 16, 2), WorkCalendar.Always.Add(Utc(2026, 12, 18, 3), -2, TimeSpan.FromHours(-1)));
    }

    [Fact]
    public void A_calendar_without_working_time_gives_no_moment()
    {
        var never = new WorkCalendar(Riyadh, new Dictionary<DayOfWeek, IReadOnlyList<WorkInterval>>());

        Assert.Null(never.Add(At(2026, 12, 13, 9), TimeSpan.FromHours(1)));
        Assert.Null(never.Add(At(2026, 12, 13, 9), TimeSpan.FromHours(-1)));
        Assert.Null(never.Add(At(2026, 12, 13, 9), 1, TimeSpan.Zero));
        Assert.Null(never.Add(At(2026, 12, 13, 9), -1, TimeSpan.Zero));
    }

    /// <summary>Sunday to Thursday, 08:00 to 12:00 and 13:00 to 17:00, in Riyadh.</summary>
    private static WorkCalendar Office(params (DateOnly Date, WorkInterval[] Hours)[] days)
    {
        WorkInterval[] hours = [new(TimeSpan.FromHours(8), TimeSpan.FromHours(12)), new(TimeSpan.FromHours(13), TimeSpan.FromHours(17))];
        var week = new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday }
            .ToDictionary(day => day, IReadOnlyList<WorkInterval> (_) => hours);
        return new WorkCalendar(Riyadh, week, days.ToDictionary(day => day.Date, IReadOnlyList<WorkInterval> (day) => day.Hours));
    }

    /// <summary>A moment written on the clock of Riyadh, which is three hours ahead of UTC all year.</summary>
    private static DateTime At(int year, int month, int day, int hour) => Utc(year, month, day, hour).AddHours(-3);

    private static DateTime Utc(int year, int month, int day, int hour) => new(year, month, day, hour, 0, 0, DateTimeKind.Utc);
}
