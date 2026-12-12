using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>Deadlines in business time: a day of a period is a working day, its hours are working hours.</summary>
public sealed class BusinessTimeTests
{
    /// <summary>Monday 14 December 2026, 09:00 UTC: the opening of the week.</summary>
    private static readonly DateTime Monday = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Guid DefinitionId = Guid.NewGuid();

    /// <summary>Monday to Friday, 09:00 to 17:00, UTC.</summary>
    private static readonly WorkCalendar Weekdays = new(
        TimeZoneInfo.Utc,
        new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
            .ToDictionary(day => day, IReadOnlyList<WorkInterval> (_) => [new WorkInterval(TimeSpan.FromHours(9), TimeSpan.FromHours(17))]));

    [Fact]
    public void one_business_day_is_the_next_working_day_and_24_business_hours_are_three()
    {
        // A sign-off due in one business day, started on Monday at opening: due on Tuesday at opening.
        var day = Start(SampleDocuments.SignOff.Replace("\"sla\": \"P1D\",", "\"sla\": \"P1D\", \"businessTime\": true,", StringComparison.Ordinal), Monday);
        Assert.Equal(Monday.AddDays(1), Assert.Single(day.Tasks).DueAt);

        // Its chain, on the same calendar: four working hours before, at the due time, one and two working days after.
        Assert.Equal(
            [Monday.AddHours(4), Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(3)],
            day.Timers.Where(timer => timer.Kind == TimerKind.Escalation).OrderBy(timer => int.Parse(timer.Ref, System.Globalization.CultureInfo.InvariantCulture)).Select(timer => timer.DueAt));

        // The same sign-off due in 24 business hours: three days of eight hours, the close of Wednesday.
        var hours = Start(SampleDocuments.SignOff.Replace("\"sla\": \"P1D\",", "\"sla\": \"PT24H\", \"businessTime\": true,", StringComparison.Ordinal), Monday);
        Assert.Equal(new DateTime(2026, 12, 16, 17, 0, 0, DateTimeKind.Utc), Assert.Single(hours.Tasks).DueAt);
    }

    [Fact]
    public void a_business_day_goes_over_the_weekend_and_begins_at_the_next_opening()
    {
        var document = SampleDocuments.SignOff.Replace("\"sla\": \"P1D\",", "\"sla\": \"P1D\", \"businessTime\": true,", StringComparison.Ordinal);

        // Friday 11:00: due on Monday 11:00.
        Assert.Equal(Monday.AddDays(7).AddHours(2), Assert.Single(Start(document, Monday.AddDays(4).AddHours(2)).Tasks).DueAt);

        // Saturday: the day begins on Monday at opening and ends on Tuesday at opening.
        Assert.Equal(Monday.AddDays(8), Assert.Single(Start(document, Monday.AddDays(5).AddHours(3)).Tasks).DueAt);
    }

    [Fact]
    public void on_the_clock_a_day_stays_24_hours()
    {
        var work = Start(SampleDocuments.SignOff, Monday.AddDays(4));
        Assert.Equal(Monday.AddDays(5), Assert.Single(work.Tasks).DueAt);
    }

    private static CaseWork Start(string json, DateTime now)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        var context = new EngineContext
        {
            Definition = new CompiledDefinition(parsed.Document),
            DefinitionId = DefinitionId,
            DefinitionVersion = 1,
            Now = now,
            Calendars = new Dictionary<Guid, WorkCalendar> { [DefinitionId] = Weekdays },
        };
        var started = CaseEngine.Start(context, new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }
}
