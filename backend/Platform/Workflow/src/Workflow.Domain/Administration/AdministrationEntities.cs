namespace Workflow.Domain.Administration;

/// <summary>
/// A value the definitions read by key: a duration, a number, a text. One row for each (owner, key, scope); the
/// owner is a client system or <c>*</c> for every one of them, the scope a scope of cases or <c>*</c>.
/// </summary>
public sealed class Setting(string owner, string key, string scope, string value, DateTime updatedAt)
{
    /// <summary>The owner, and the scope, that stand for every one.</summary>
    public const string Any = "*";

    public string Owner { get; private set; } = owner;

    public string Key { get; private set; } = key;

    public string Scope { get; private set; } = scope;

    /// <summary>The value as JSON.</summary>
    public string Value { get; set; } = value;

    public DateTime UpdatedAt { get; set; } = updatedAt;

    public Guid? UpdatedBy { get; set; }

    public long RowVersion { get; set; }
}

/// <summary>
/// A stored calendar: the time zone, the working week and the days that differ from it, as the administrator wrote
/// them. <see cref="WorkCalendar"/> is the same calendar read for arithmetic.
/// </summary>
public sealed class CalendarRecord(string owner, string code, string timeZone, string week, string days, DateTime updatedAt)
{
    public string Owner { get; private set; } = owner;

    public string Code { get; private set; } = code;

    /// <summary>An IANA name, such as <c>Asia/Riyadh</c>.</summary>
    public string TimeZone { get; set; } = timeZone;

    /// <summary>JSON: the English name of a day to its intervals, each <c>HH:mm-HH:mm</c>; a day not named is a day off.</summary>
    public string Week { get; set; } = week;

    /// <summary>JSON: a date (<c>yyyy-MM-dd</c>) to its intervals; no interval is a holiday.</summary>
    public string Days { get; set; } = days;

    public DateTime UpdatedAt { get; set; } = updatedAt;

    public Guid? UpdatedBy { get; set; }

    public long RowVersion { get; set; }
}
