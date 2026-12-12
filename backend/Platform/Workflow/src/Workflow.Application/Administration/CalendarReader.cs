using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Workflow.Application.Configuration;
using Workflow.Domain.Administration;

namespace Workflow.Application.Administration;

/// <summary>
/// Reads a calendar from the form it is written in (a time zone, a week of <c>HH:mm-HH:mm</c> intervals, the days
/// that differ) into the calendar the engine counts on.
/// </summary>
internal static class CalendarReader
{
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly ConcurrentDictionary<string, WorkCalendar> Stored = new(StringComparer.Ordinal);

    /// <summary>The calendar of a stored row; the same text is read once.</summary>
    public static WorkCalendar Of(CalendarRecord record) =>
        Stored.GetOrAdd(record.TimeZone + "\n" + record.Week + "\n" + record.Days, _ =>
        {
            var problems = new List<string>();
            return Read(record.TimeZone, Map(record.Week), Map(record.Days), problems)
                ?? throw new InvalidOperationException($"Calendar {record.Owner}/{record.Code} cannot be read: {problems[0]}");
        });

    /// <summary>The calendar of the configuration: the one a definition gets when no stored calendar has its code.</summary>
    public static WorkCalendar Of(WorkflowCalendarOptions options) =>
        new(options.GetTimeZone(), Intervals(options.GetWeek()));

    /// <summary>The calendar, or null with what is wrong in <paramref name="problems"/>.</summary>
    public static WorkCalendar? Read(
        string? timeZone,
        IReadOnlyDictionary<string, string[]>? week,
        IReadOnlyDictionary<string, string[]>? days,
        List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(timeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
        {
            problems.Add($"timeZone '{timeZone}' is not a time zone this server knows: write an IANA name such as Asia/Riyadh.");
            zone = TimeZoneInfo.Utc;
        }

        var usual = WorkingWeek.Read(week, "week", problems);
        var special = new Dictionary<DateOnly, IReadOnlyList<WorkInterval>>();
        foreach (var (text, written) in days ?? new Dictionary<string, string[]>())
        {
            if (!DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                problems.Add($"days:{text} is not a date: write yyyy-MM-dd.");
                continue;
            }

            var intervals = new List<WorkInterval>();
            foreach (var item in written ?? [])
            {
                if (WorkingWeek.TryReadInterval(item, out var interval))
                {
                    intervals.Add(new WorkInterval(interval.From, interval.To));
                }
                else
                {
                    problems.Add($"days:{text} has an interval that cannot be read ('{item}'): write HH:mm-HH:mm between 00:00 and 24:00, the start before the end.");
                }
            }

            intervals.Sort((first, second) => first.From.CompareTo(second.From));
            if (intervals.Zip(intervals.Skip(1)).Any(pair => pair.Second.From < pair.First.To))
            {
                problems.Add($"days:{text} has intervals that overlap.");
            }

            special[date] = intervals;
        }

        return problems.Count == 0 ? new WorkCalendar(zone, Intervals(usual), special) : null;
    }

    public static string Json(IReadOnlyDictionary<string, string[]>? map) =>
        JsonSerializer.Serialize((map ?? new Dictionary<string, string[]>()).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary(entry => entry.Key, entry => entry.Value ?? []));

    public static Dictionary<string, string[]> Map(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) ?? [];

    private static Dictionary<DayOfWeek, IReadOnlyList<WorkInterval>> Intervals(
        IReadOnlyDictionary<DayOfWeek, IReadOnlyList<(TimeSpan From, TimeSpan To)>> week) =>
        week.ToDictionary(day => day.Key, IReadOnlyList<WorkInterval> (day) => [.. day.Value.Select(interval => new WorkInterval(interval.From, interval.To))]);
}
