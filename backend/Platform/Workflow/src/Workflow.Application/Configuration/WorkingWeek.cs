using System.Globalization;
using System.Text.RegularExpressions;

namespace Workflow.Application.Configuration;

/// <summary>
/// Reads a working week from the form the settings carry it in: the English name of a day to the list of its working
/// intervals, each <c>HH:mm-HH:mm</c> between 00:00 and 24:00.
/// </summary>
internal static partial class WorkingWeek
{
    private static readonly DayOfWeek[] Days = Enum.GetValues<DayOfWeek>();

    private static readonly TimeSpan EndOfDay = TimeSpan.FromHours(24);

    /// <summary>
    /// The intervals of each of the seven days, the earliest first; a day off has none. A week that names no interval
    /// is every day from 00:00 to 24:00. What cannot be read is added to <paramref name="problems"/>, one line for
    /// each day, starting with the key of that day under <paramref name="key"/>.
    /// </summary>
    public static IReadOnlyDictionary<DayOfWeek, IReadOnlyList<(TimeSpan From, TimeSpan To)>> Read(
        IReadOnlyDictionary<string, string[]>? week, string key, List<string> problems)
    {
        var read = Days.ToDictionary(day => day, _ => new List<(TimeSpan From, TimeSpan To)>());
        var named = new HashSet<DayOfWeek>();

        foreach (var (name, intervals) in (week ?? new Dictionary<string, string[]>()).OrderBy(day => day.Key, StringComparer.Ordinal))
        {
            if (!TryReadDay(name, out var day))
            {
                problems.Add($"{key}:{name} is not a day of the week: write Sunday, Monday, Tuesday, Wednesday, Thursday, Friday or Saturday.");
                continue;
            }

            if (!named.Add(day))
            {
                problems.Add($"{key}:{name} names {day} a second time: write each day once.");
                continue;
            }

            var unread = new List<string>();
            foreach (var text in intervals ?? [])
            {
                if (TryReadInterval(text, out var interval))
                {
                    read[day].Add(interval);
                }
                else
                {
                    unread.Add($"'{text}'");
                }
            }

            if (unread.Count > 0)
            {
                problems.Add(
                    $"{key}:{name} has an interval that cannot be read ({string.Join(", ", unread)}): write HH:mm-HH:mm "
                    + "between 00:00 and 24:00, the start before the end.");
                continue;
            }

            read[day].Sort((first, second) => first.From.CompareTo(second.From));
            for (var i = 1; i < read[day].Count; i++)
            {
                if (read[day][i].From < read[day][i - 1].To)
                {
                    problems.Add($"{key}:{name} has intervals that overlap: {Text(read[day][i - 1])} and {Text(read[day][i])}.");
                    break;
                }
            }
        }

        var everyDay = read.Values.All(intervals => intervals.Count == 0);
        return read.ToDictionary(
            day => day.Key,
            day => (IReadOnlyList<(TimeSpan From, TimeSpan To)>)(everyDay ? [(TimeSpan.Zero, EndOfDay)] : day.Value));
    }

    private static bool TryReadDay(string name, out DayOfWeek day)
    {
        // Not Enum.TryParse: it also reads "3", and a number says nothing to the person who reads the settings.
        foreach (var known in Days)
        {
            if (string.Equals(known.ToString(), name, StringComparison.OrdinalIgnoreCase))
            {
                day = known;
                return true;
            }
        }

        day = default;
        return false;
    }

    internal static bool TryReadInterval(string? text, out (TimeSpan From, TimeSpan To) interval)
    {
        interval = default;
        var match = Interval().Match(text ?? string.Empty);
        if (!match.Success)
        {
            return false;
        }

        var from = TimeOfDay(match.Groups["fromHour"].Value, match.Groups["fromMinute"].Value);
        var to = TimeOfDay(match.Groups["toHour"].Value, match.Groups["toMinute"].Value);
        if (from >= to || to > EndOfDay)
        {
            return false;
        }

        interval = (from, to);
        return true;
    }

    private static TimeSpan TimeOfDay(string hour, string minute) =>
        new(int.Parse(hour, CultureInfo.InvariantCulture), int.Parse(minute, CultureInfo.InvariantCulture), 0);

    private static string Text((TimeSpan From, TimeSpan To) interval) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)interval.From.TotalHours:00}:{interval.From.Minutes:00}-{(int)interval.To.TotalHours:00}:{interval.To.Minutes:00}");

    [GeneratedRegex(@"^(?<fromHour>[01][0-9]|2[0-4]):(?<fromMinute>[0-5][0-9])-(?<toHour>[01][0-9]|2[0-4]):(?<toMinute>[0-5][0-9])\z")]
    private static partial Regex Interval();
}
