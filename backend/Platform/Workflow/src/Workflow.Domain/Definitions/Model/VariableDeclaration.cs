using Workflow.Domain.Data;

namespace Workflow.Domain.Definitions.Model;

/// <summary>The types of a variable and of a message payload field (docs/plans/WORKFLOW-PLAN.md §3.1), in the plan's words.</summary>
public enum VariableType
{
    String,
    Number,
    Boolean,
    Date,
    Datetime,
    Array,
    Object,
}

/// <summary>
/// One declared variable, or one field of a message payload (the same grammar): its type and its constraints. A
/// constraint is null when the document did not write it.
/// </summary>
public sealed record VariableDeclaration
{
    public required VariableType Type { get; init; }

    public bool? Required { get; init; }

    public decimal? Min { get; init; }

    public decimal? Max { get; init; }

    public int? MaxLength { get; init; }

    /// <summary>The values the variable may take, in document order.</summary>
    public ValueList<DataValue>? Enum { get; init; }

    /// <summary>True: masked in history, never logged, never sent in an event.</summary>
    public bool? Sensitive { get; init; }

    /// <summary><see cref="Required"/>, false when not written.</summary>
    public bool EffectiveRequired => Required ?? false;

    /// <summary><see cref="Sensitive"/>, false when not written.</summary>
    public bool EffectiveSensitive => Sensitive ?? false;
}
