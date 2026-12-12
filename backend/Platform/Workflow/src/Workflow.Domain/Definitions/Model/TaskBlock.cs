using Workflow.Domain.Data;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Model;

/// <summary>How a new task finds its holder (docs/plans/WORKFLOW-PLAN.md §8), in the plan's words.</summary>
public enum TaskAssignment
{
    Offer,
    Distribute,
    Direct,
    Starter,
    Retain,
}

/// <summary>Where a task's deadline starts counting.</summary>
public enum SlaFrom
{
    StepEntry,
    CaseStart,
}

/// <summary>
/// The <c>task</c> object of a task step as it is written (§3.2). Which properties may stand together is not judged
/// here: <c>multi</c> excludes <c>assignment</c>, <c>queue</c> and <c>holderOnly</c> (WF015).
/// </summary>
public sealed record TaskBlock
{
    /// <summary>The title of the task; each language may hold placeholders (<see cref="TitleTemplate"/>).</summary>
    public required BilingualText Title { get; init; }

    /// <summary>The code of the queue the task is listed and distributed in.</summary>
    public string? Queue { get; init; }

    /// <summary>Who may work the task; not written = the audience of the queue.</summary>
    public ActorRule? Actors { get; init; }

    public TaskAssignment? Assignment { get; init; }

    /// <summary>With <c>retain</c>: the step whose last performer gets the task; not written = the last performer in the case tree.</summary>
    public string? RetainFrom { get; init; }

    public bool? HolderOnly { get; init; }

    /// <summary>One task for each resolved person, with a completion rule.</summary>
    public MultiBlock? Multi { get; init; }

    public DurationSpec? Sla { get; init; }

    public SlaFrom? SlaFrom { get; init; }

    /// <summary>True: <see cref="Sla"/> and the offsets of <see cref="Escalation"/> are counted on the case's calendar.</summary>
    public bool? BusinessTime { get; init; }

    /// <summary>What happens around the due time, in document order.</summary>
    public ValueList<EscalationEntry>? Escalation { get; init; }

    /// <summary>Who gets the task when it would have no candidate and no holder.</summary>
    public ActorRule? Fallback { get; init; }

    /// <summary><see cref="HolderOnly"/>, false when not written: a candidate may complete the task while it is Ready.</summary>
    public bool EffectiveHolderOnly => HolderOnly ?? false;

    /// <summary><see cref="SlaFrom"/>, <c>stepEntry</c> when not written.</summary>
    public SlaFrom EffectiveSlaFrom => SlaFrom ?? Model.SlaFrom.StepEntry;

    /// <summary><see cref="BusinessTime"/>, false when not written.</summary>
    public bool EffectiveBusinessTime => BusinessTime ?? false;

    /// <summary>
    /// <see cref="Assignment"/>, or the default of §3.2 when not written: <c>distribute</c> when the step's queue is a
    /// push queue, else <c>offer</c>. Pass false for a step with no queue. (That the queue's live row, not the pinned
    /// step, decides between <c>offer</c> and <c>distribute</c> when a task is created is the engine's rule, §8.)
    /// </summary>
    public TaskAssignment EffectiveAssignment(bool queueIsPush) =>
        Assignment ?? (queueIsPush ? TaskAssignment.Distribute : TaskAssignment.Offer);
}

/// <summary>How the tasks of a multi-person step are created.</summary>
public enum MultiMode
{
    Parallel,
    Sequential,
}

/// <summary><c>"multi"</c>: one task for each participant, and the rule that decides each manual task transition of the step.</summary>
public sealed record MultiBlock
{
    public required MultiMode Mode { get; init; }

    /// <summary>The rule of each manual task transition, by transition code.</summary>
    public required OrderedMap<CompletionRule> Completion { get; init; }
}

/// <summary>The words of a completion rule; <see cref="Count"/> is written <c>{ "count": n }</c>.</summary>
public enum CompletionKind
{
    Any,
    All,
    Count,
}

/// <summary>When the votes for one transition decide a multi-person step: <c>"any"</c>, <c>"all"</c> or <c>{ "count": n }</c>.</summary>
public sealed record CompletionRule
{
    private CompletionRule(CompletionKind kind, int? count)
    {
        Kind = kind;
        Count = count;
    }

    public static CompletionRule Any { get; } = new(CompletionKind.Any, null);

    public static CompletionRule All { get; } = new(CompletionKind.All, null);

    public CompletionKind Kind { get; }

    /// <summary>The number of votes that decide; written only with <see cref="CompletionKind.Count"/>.</summary>
    public int? Count { get; }

    /// <summary><c>{ "count": n }</c>. Any number is accepted here: its bounds are WF015.</summary>
    public static CompletionRule OfCount(int count) => new(CompletionKind.Count, count);
}

/// <summary>What an escalation entry does when its time comes.</summary>
public enum EscalationAction
{
    Notify,
    Reassign,
    Move,
}

/// <summary>
/// One entry of a task's <c>escalation</c>: at <see cref="After"/> — an offset from the due time, negative for a
/// reminder — it notifies, reassigns or moves. A parsed entry has the properties of its action and no other:
/// <see cref="To"/> and <see cref="Template"/> for <c>notify</c>, <see cref="To"/> for <c>reassign</c>,
/// <see cref="Transition"/> for <c>move</c>.
/// </summary>
public sealed record EscalationEntry
{
    public required DurationSpec After { get; init; }

    public required EscalationAction Action { get; init; }

    /// <summary><c>notify</c>, <c>reassign</c>: the people concerned.</summary>
    public ActorRule? To { get; init; }

    /// <summary><c>notify</c>: the template name, in the client system's words.</summary>
    public string? Template { get; init; }

    /// <summary><c>move</c>: the code of a timer transition of the step that has no <c>wait</c>.</summary>
    public string? Transition { get; init; }
}
