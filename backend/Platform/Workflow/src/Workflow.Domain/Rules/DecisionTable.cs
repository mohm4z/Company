using Workflow.Domain.Data;

namespace Workflow.Domain.Rules;

/// <summary>How a decision table picks among the rules that match: the first one, or the only one (more than one is a data error).</summary>
public enum HitPolicy
{
    First,
    Unique,
}

/// <summary>
/// A decision table of §3.1 as it is written: rules in document order and the outputs when none matches. Run by the
/// <c>decide</c> effect. Syntax only: evaluating it is not done here.
/// </summary>
public sealed record DecisionTable
{
    public required string Code { get; init; }

    public required HitPolicy HitPolicy { get; init; }

    public required ValueList<DecisionRule> Rules { get; init; }

    /// <summary>The outputs when no rule matches. Always written (WF017).</summary>
    public required OrderedMap<DataValue> Default { get; init; }
}

/// <summary>One rule of a decision table: when <see cref="When"/> holds, the outputs are <see cref="Then"/>.</summary>
public sealed record DecisionRule
{
    public required Condition When { get; init; }

    /// <summary>The outputs: a literal for each output key.</summary>
    public required OrderedMap<DataValue> Then { get; init; }
}
