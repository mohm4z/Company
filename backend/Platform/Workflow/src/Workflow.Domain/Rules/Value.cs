using Workflow.Domain.Data;

namespace Workflow.Domain.Rules;

/// <summary>
/// A value of §3.3 as it is written: <see cref="LiteralValue"/>, <see cref="ReferenceValue"/> or <see cref="NowValue"/>.
/// Used by effects, job input, call input and message mappings. Syntax only.
/// </summary>
public abstract record Value
{
    private protected Value()
    {
    }
}

/// <summary>A literal: any JSON value. A literal map never holds a key that starts with <c>$</c>.</summary>
public sealed record LiteralValue(DataValue Literal) : Value;

/// <summary><c>{ "$": "&lt;field&gt;" }</c>: the value of a field when the effect runs.</summary>
public sealed record ReferenceValue(FieldPath Path) : Value;

/// <summary><c>{ "$now": true }</c>: the time of the trigger.</summary>
public sealed record NowValue : Value
{
    public static NowValue Instance { get; } = new();
}
