namespace Workflow.Domain.Rules;

/// <summary>
/// A duration of §3.2 as it is written: <see cref="LiteralDuration"/>, <see cref="SettingDuration"/> or
/// <see cref="ReferenceDuration"/>. Used by <c>sla</c>, <c>wait</c>, <c>after</c>, <c>backoff</c>, <c>timeout</c>,
/// <c>keepFor</c> and <c>returnAfterAbsence</c>. Whether it counts business time is said beside it, by the
/// <c>businessTime</c> of the task or of the timer transition. Syntax only: no sign, bound or place is judged here.
/// </summary>
public abstract record DurationSpec
{
    private protected DurationSpec()
    {
    }
}

/// <summary>An ISO-8601 literal: <c>"P2D"</c>.</summary>
public sealed record LiteralDuration(IsoPeriod Period) : DurationSpec;

/// <summary><c>{ "setting": "key" }</c>: the duration a setting holds.</summary>
public sealed record SettingDuration(string Key) : DurationSpec;

/// <summary><c>{ "$": "&lt;field&gt;" }</c>: a field whose value is an ISO-8601 duration text.</summary>
public sealed record ReferenceDuration(FieldPath Path) : DurationSpec;
