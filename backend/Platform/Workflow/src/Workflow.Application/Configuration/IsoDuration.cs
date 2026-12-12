using System.Xml;

namespace Workflow.Application.Configuration;

/// <summary>
/// Reads the ISO-8601 durations of the settings (<c>PT30M</c>, <c>P7D</c>), the form a definition also uses for its
/// durations. Days, hours, minutes and seconds are exact; a month counts as 30 days and a year as 365.
/// </summary>
internal static class IsoDuration
{
    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            value = XmlConvert.ToTimeSpan(text);
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>The duration of setting <paramref name="key"/>. Settings are checked at start, so this fails only for a value set in code.</summary>
    public static TimeSpan Parse(string? text, string key) =>
        TryParse(text, out var value)
            ? value
            : throw new FormatException($"{key} '{text}' is not an ISO-8601 duration such as PT30M or P7D.");
}
