using Workflow.Domain.Data;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Model;

/// <summary>What happens to a message no step waits for (docs/plans/WORKFLOW-PLAN.md §3.1).</summary>
public enum WhenNotAwaited
{
    Keep,
    Refuse,
}

/// <summary>One message of a definition as it is written: its name, the payload it carries and what happens when nobody waits for it.</summary>
public sealed record MessageDeclaration
{
    public required string Name { get; init; }

    /// <summary>The fields of <c>message.*</c>, by field key: the grammar of variables.</summary>
    public OrderedMap<VariableDeclaration>? Payload { get; init; }

    public WhenNotAwaited? WhenNotAwaited { get; init; }

    /// <summary>How long a kept message waits; written only with <c>keep</c> (WF019). Not written = <c>Workflow:Messages:KeepFor</c>.</summary>
    public DurationSpec? KeepFor { get; init; }

    /// <summary>Written when a delivery with no open case starts one.</summary>
    public MessageStarts? Starts { get; init; }

    /// <summary><see cref="WhenNotAwaited"/>, <c>refuse</c> when not written.</summary>
    public WhenNotAwaited EffectiveWhenNotAwaited => WhenNotAwaited ?? Model.WhenNotAwaited.Refuse;
}

/// <summary><c>"starts"</c>: the variables a starting delivery writes, each from a value that reads the payload.</summary>
public sealed record MessageStarts
{
    /// <summary>A value for each variable key.</summary>
    public OrderedMap<Value>? Variables { get; init; }
}
