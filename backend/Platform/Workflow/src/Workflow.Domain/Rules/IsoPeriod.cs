using System.Globalization;
using System.Text;

namespace Workflow.Domain.Rules;

/// <summary>
/// An ISO-8601 duration as a definition writes it: <c>P2D</c>, <c>PT30M</c>, <c>P1DT4H</c>, and with a leading minus
/// (<c>-PT4H</c>) where an escalation offset lies before the due time. Days and the time of day are kept apart, because
/// on a business calendar a day is a working day while hours and minutes are working time: <c>P1D</c> and <c>PT24H</c>
/// are different periods. Hours, minutes and seconds are one amount of time: <c>PT90M</c> equals <c>PT1H30M</c>.
/// Whole numbers only; weeks, months and years are not part of the language.
/// </summary>
public readonly record struct IsoPeriod
{
    /// <summary>The same grammar as a regular expression, for the published schema (it also needs one component at least).</summary>
    public const string Pattern = @"^-?P(?=\d|T\d)(\d{1,9}D)?(T(?=\d)(\d{1,9}H)?(\d{1,9}M)?(\d{1,9}S)?)?$";

    private const long SecondsPerDay = 86_400;
    private const int MaxDigits = 9;

    private static readonly long MaxTotalSeconds = (long)TimeSpan.MaxValue.TotalSeconds;

    private readonly int _days;
    private readonly long _timeSeconds;
    private readonly bool _negative;

    private IsoPeriod(int days, long timeSeconds, bool negative)
    {
        _days = days;
        _timeSeconds = timeSeconds;
        _negative = negative && (days != 0 || timeSeconds != 0);
    }

    /// <summary><c>PT0S</c>.</summary>
    public static IsoPeriod Zero => default;

    /// <summary>True when the period lies before its reference point (<c>-PT4H</c>). Zero is never negative.</summary>
    public bool IsNegative => _negative;

    public bool IsZero => _days == 0 && _timeSeconds == 0;

    /// <summary>The days, without the sign.</summary>
    public int Days => _days;

    /// <summary>The whole hours of the time of day, without the sign; 24 and more when the text says so (<c>PT36H</c>).</summary>
    public int Hours => (int)(_timeSeconds / 3600);

    /// <summary>The minutes left after the hours, 0 to 59, without the sign.</summary>
    public int Minutes => (int)(_timeSeconds % 3600 / 60);

    /// <summary>The seconds left after the minutes, 0 to 59, without the sign.</summary>
    public int Seconds => (int)(_timeSeconds % 60);

    /// <summary>Hours, minutes and seconds as one amount of time, without the sign and without the days.</summary>
    public TimeSpan Time => TimeSpan.FromSeconds(_timeSeconds);

    /// <summary>The whole period on the clock, a day counted as 24 hours, with the sign. Business time is not this: it is counted on a calendar.</summary>
    public TimeSpan Total
    {
        get
        {
            var seconds = (_days * SecondsPerDay) + _timeSeconds;
            return TimeSpan.FromSeconds(_negative ? -seconds : seconds);
        }
    }

    /// <summary>
    /// Reads a duration. Never throws: false for null, for text that is not of the form <c>[-]P[nD][T[nH][nM][nS]]</c>,
    /// for a component of more than nine digits and for a period longer than a <see cref="TimeSpan"/> holds.
    /// </summary>
    public static bool TryParse(string? text, out IsoPeriod period)
    {
        period = default;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var position = 0;
        var negative = text[0] == '-';
        if (negative)
        {
            position++;
        }

        if (position >= text.Length || text[position] != 'P')
        {
            return false;
        }

        position++;
        long days = 0;
        long hours = 0;
        long minutes = 0;
        long seconds = 0;
        var components = 0;
        var inTime = false;
        var lastRank = 0;

        while (position < text.Length)
        {
            if (text[position] == 'T')
            {
                if (inTime)
                {
                    return false;
                }

                inTime = true;
                lastRank = 1;
                position++;
                if (position >= text.Length)
                {
                    return false;
                }

                continue;
            }

            var start = position;
            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }

            var digits = position - start;
            if (digits is 0 or > MaxDigits || position >= text.Length)
            {
                return false;
            }

            var number = long.Parse(text.AsSpan(start, digits), NumberStyles.None, CultureInfo.InvariantCulture);
            var rank = (text[position], inTime) switch
            {
                ('D', false) => 1,
                ('H', true) => 2,
                ('M', true) => 3,
                ('S', true) => 4,
                _ => 0,
            };
            if (rank == 0 || rank <= lastRank)
            {
                return false;
            }

            switch (rank)
            {
                case 1:
                    days = number;
                    break;
                case 2:
                    hours = number;
                    break;
                case 3:
                    minutes = number;
                    break;
                default:
                    seconds = number;
                    break;
            }

            lastRank = rank;
            components++;
            position++;
        }

        if (components == 0)
        {
            return false;
        }

        // Nine digits a component: none of these sums can overflow a long.
        var timeSeconds = (hours * 3600) + (minutes * 60) + seconds;
        if ((days * SecondsPerDay) + timeSeconds > MaxTotalSeconds)
        {
            return false;
        }

        period = new IsoPeriod((int)days, timeSeconds, negative);
        return true;
    }

    /// <summary>The duration <paramref name="text"/>; a <see cref="FormatException"/> when <see cref="TryParse"/> refuses it.</summary>
    public static IsoPeriod Parse(string text) =>
        TryParse(text, out var period) ? period : throw new FormatException($"'{text}' is not an ISO-8601 duration such as P2D, PT30M or P1DT4H.");

    /// <summary>The one spelling of the period: <c>P1DT4H</c>, <c>PT1H30M</c>, <c>-PT4H</c>; zero is <c>PT0S</c>.</summary>
    public override string ToString()
    {
        if (IsZero)
        {
            return "PT0S";
        }

        var text = new StringBuilder(16);
        if (_negative)
        {
            text.Append('-');
        }

        text.Append('P');
        if (_days > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"{_days}D");
        }

        if (_timeSeconds > 0)
        {
            text.Append('T');
            if (Hours > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"{Hours}H");
            }

            if (Minutes > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"{Minutes}M");
            }

            if (Seconds > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"{Seconds}S");
            }
        }

        return text.ToString();
    }
}
