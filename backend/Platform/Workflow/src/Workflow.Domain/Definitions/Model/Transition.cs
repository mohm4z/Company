using Workflow.Domain.Data;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Model;

/// <summary>
/// The eight words of a transition's <c>trigger</c> (docs/plans/WORKFLOW-PLAN.md §3.4). A word of the document model: it is
/// never stored (what a history line stores is the engine's <c>TriggerKind</c>).
/// </summary>
public enum TransitionTrigger
{
    Manual,
    Automatic,
    Timer,
    Message,
    JobCompleted,
    JobFailed,
    Joined,
    Deadlock,
}

/// <summary>What a manual transition is taken on: a task (by completing it) or the case itself.</summary>
public enum TransitionOn
{
    Task,
    Case,
}

/// <summary>
/// One transition as it is written (§3.4). The properties after <see cref="Order"/> are null when the document did not
/// write them. A parsed transition is guaranteed this much about its trigger: a <c>manual</c> one has a
/// <see cref="Name"/>; a <c>message</c> one has a <see cref="Message"/> and no other has; <see cref="Wait"/> and
/// <see cref="BusinessTime"/> stand only on a <c>timer</c> one, <see cref="ErrorCode"/> only on a <c>jobFailed</c> one.
/// Everything else about what a trigger may carry is WF008.
/// </summary>
public sealed record Transition
{
    public required string Code { get; init; }

    /// <summary>The code of the step the transition leaves.</summary>
    public required string From { get; init; }

    /// <summary>The code of the step the transition enters.</summary>
    public required string To { get; init; }

    public required TransitionTrigger Trigger { get; init; }

    /// <summary>The place of the transition among those of its step: they are evaluated by <c>order</c>, then by code.</summary>
    public required int Order { get; init; }

    public BilingualText? Name { get; init; }

    public TransitionOn? On { get; init; }

    public Condition? Condition { get; init; }

    public TransitionRights? Rights { get; init; }

    /// <summary>The fields a person fills in to take the transition, in document order.</summary>
    public ValueList<FormField>? Form { get; init; }

    public bool? RequiresComment { get; init; }

    public bool? RequiresReason { get; init; }

    /// <summary>The code of the reason list a reason is chosen from.</summary>
    public string? ReasonList { get; init; }

    public ValueList<Effect>? Effects { get; init; }

    /// <summary><c>timer</c>: how long after the step is entered the transition fires; not written = an escalation <c>move</c> fires it.</summary>
    public DurationSpec? Wait { get; init; }

    /// <summary><c>timer</c>: true counts <see cref="Wait"/> on the case's calendar.</summary>
    public bool? BusinessTime { get; init; }

    /// <summary><c>message</c>: the name of the message that fires the transition.</summary>
    public string? Message { get; init; }

    /// <summary><c>jobFailed</c>: the transition is taken only for this error code; not written = for any failure left over.</summary>
    public string? ErrorCode { get; init; }

    /// <summary><see cref="On"/>, <c>task</c> when not written. Meaningful on a manual transition only.</summary>
    public TransitionOn EffectiveOn => On ?? TransitionOn.Task;

    /// <summary><see cref="RequiresComment"/>, false when not written.</summary>
    public bool EffectiveRequiresComment => RequiresComment ?? false;

    /// <summary><see cref="RequiresReason"/>, false when not written.</summary>
    public bool EffectiveRequiresReason => RequiresReason ?? false;

    /// <summary><see cref="BusinessTime"/>, false when not written.</summary>
    public bool EffectiveBusinessTime => BusinessTime ?? false;

    /// <summary>True for a task action: a manual transition taken by completing a task.</summary>
    public bool IsTaskAction => Trigger == TransitionTrigger.Manual && EffectiveOn == TransitionOn.Task;

    /// <summary>True for a case action: a manual transition taken on the case, with no task.</summary>
    public bool IsCaseAction => Trigger == TransitionTrigger.Manual && EffectiveOn == TransitionOn.Case;
}

/// <summary><c>"rights"</c>: who may take a manual transition, beyond being able to work the task.</summary>
public sealed record TransitionRights
{
    /// <summary>Narrows who may take a task action; the whole rule of who may take a case action.</summary>
    public ActorRule? Allow { get; init; }

    /// <summary>True: the person who started the root case may not take the transition.</summary>
    public bool? NotStarter { get; init; }

    /// <summary>Step codes: whoever acted in one of these steps, anywhere in the case tree, may not take the transition.</summary>
    public ValueList<string>? NotActorOf { get; init; }

    /// <summary><see cref="NotStarter"/>, false when not written.</summary>
    public bool EffectiveNotStarter => NotStarter ?? false;
}

/// <summary>The types of a form field (§3.4), in the plan's words.</summary>
public enum FormFieldType
{
    Text,
    Textarea,
    Number,
    Boolean,
    Date,
    Datetime,
    Select,
    Multiselect,
}

/// <summary>One field of a transition's form. It writes the declared variable of the same key.</summary>
public sealed record FormField
{
    public required string Key { get; init; }

    public required BilingualText Label { get; init; }

    public required FormFieldType Type { get; init; }

    public bool? Required { get; init; }

    public decimal? Min { get; init; }

    public decimal? Max { get; init; }

    public int? MaxLength { get; init; }

    /// <summary>The choices of a <c>select</c> or a <c>multiselect</c> field, in document order.</summary>
    public ValueList<FormOption>? Options { get; init; }

    /// <summary><see cref="Required"/>, false when not written.</summary>
    public bool EffectiveRequired => Required ?? false;
}

/// <summary>One choice of a form field: the value it writes and the label a person sees.</summary>
public sealed record FormOption(DataValue Value, BilingualText Label);
