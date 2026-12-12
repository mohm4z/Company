using Workflow.Domain.Data;

namespace Workflow.Domain.Rules;

/// <summary>The closed catalogue of effects (docs/plans/WORKFLOW-PLAN.md §3.4): the words of <c>"do"</c>.</summary>
public enum EffectKind
{
    SetVariables,
    Increment,
    Decide,
    SetPriority,
    RaiseSignal,
    Notify,
}

/// <summary>
/// One effect of §3.4 as it is written, one type for each word of <c>"do"</c>. Effects stand in a step's
/// <c>onEnter</c> and <c>onExit</c> and in a transition's <c>effects</c>. Syntax only: running one is the engine's work.
/// </summary>
public abstract record Effect
{
    private protected Effect()
    {
    }

    /// <summary>The word of <c>"do"</c>.</summary>
    public abstract EffectKind Do { get; }
}

/// <summary><c>setVariables</c>: writes declared variables. <see cref="Set"/> maps a variable key to its value.</summary>
public sealed record SetVariablesEffect : Effect
{
    public override EffectKind Do => EffectKind.SetVariables;

    public required OrderedMap<Value> Set { get; init; }
}

/// <summary><c>increment</c>: adds to a declared number variable; an absent variable counts as 0.</summary>
public sealed record IncrementEffect : Effect
{
    public override EffectKind Do => EffectKind.Increment;

    public required string Variable { get; init; }

    public decimal? By { get; init; }

    /// <summary><see cref="By"/>, 1 when not written.</summary>
    public decimal EffectiveBy => By ?? 1m;
}

/// <summary><c>decide</c>: runs the decision table <see cref="Decision"/> and writes its outputs under the variable <see cref="Into"/>.</summary>
public sealed record DecideEffect : Effect
{
    public override EffectKind Do => EffectKind.Decide;

    public required string Decision { get; init; }

    public required string Into { get; init; }
}

/// <summary><c>setPriority</c>: sets the case priority (0–9).</summary>
public sealed record SetPriorityEffect : Effect
{
    public override EffectKind Do => EffectKind.SetPriority;

    public required Value Value { get; init; }
}

/// <summary><c>raiseSignal</c>: emits <c>CaseSignalRaised</c> with a type and a payload in the client system's words.</summary>
public sealed record RaiseSignalEffect : Effect
{
    public override EffectKind Do => EffectKind.RaiseSignal;

    public required string Type { get; init; }

    public required OrderedMap<Value> Payload { get; init; }
}

/// <summary><c>notify</c>: emits <c>TaskNotificationRequested</c> for the people of <see cref="To"/> with a template name.</summary>
public sealed record NotifyEffect : Effect
{
    public override EffectKind Do => EffectKind.Notify;

    public required ActorRule To { get; init; }

    public required string Template { get; init; }
}
