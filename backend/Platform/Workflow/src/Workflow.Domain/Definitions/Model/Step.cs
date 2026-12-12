using Workflow.Domain.Data;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Model;

/// <summary>What entering a step creates (docs/plans/WORKFLOW-PLAN.md §3.2), in the plan's words.</summary>
public enum StepKind
{
    Start,
    Route,
    Task,
    Wait,
    Job,
    Fork,
    Call,
    End,
}

/// <summary>
/// One step as it is written. The blocks below <see cref="OnExit"/> belong to one kind each: a parsed step has the
/// blocks of its own kind and no other — <see cref="Task"/> on a task step, <see cref="Job"/> on a job step,
/// <see cref="Branches"/> and <see cref="Join"/> (and maybe <see cref="EndEarlyOn"/>) on a fork, <see cref="Call"/> on
/// a call step, <see cref="Outcome"/> on an end. A start, a route and a wait step have none.
/// </summary>
public sealed record Step
{
    public required string Code { get; init; }

    public required StepKind Kind { get; init; }

    public required BilingualText Name { get; init; }

    public ValueList<Effect>? OnEnter { get; init; }

    public ValueList<Effect>? OnExit { get; init; }

    /// <summary>Kind <c>task</c>: the human task or tasks the step creates.</summary>
    public TaskBlock? Task { get; init; }

    /// <summary>Kind <c>job</c>: the job a client system performs.</summary>
    public JobBlock? Job { get; init; }

    /// <summary>Kind <c>fork</c>: one child branch for each entry, in document order.</summary>
    public ValueList<ForkBranch>? Branches { get; init; }

    /// <summary>Kind <c>fork</c>: how many branches must arrive before the step is left.</summary>
    public Join? Join { get; init; }

    /// <summary>Kind <c>fork</c>: a branch that ends with one of these outcomes fires the join at once.</summary>
    public ValueList<string>? EndEarlyOn { get; init; }

    /// <summary>Kind <c>call</c>: the child case on another definition.</summary>
    public CallBlock? Call { get; init; }

    /// <summary>Kind <c>end</c>: the outcome the case, or the branch, closes with.</summary>
    public string? Outcome { get; init; }
}

/// <summary>One branch of a fork: the steps reachable from <see cref="Start"/>, and the variables it hands to its parent.</summary>
public sealed record ForkBranch
{
    public required string Code { get; init; }

    /// <summary>The code of the branch's first step.</summary>
    public required string Start { get; init; }

    /// <summary>Variable keys written to the parent as <c>branches.&lt;CODE&gt;.&lt;key&gt;</c> when the branch ends.</summary>
    public ValueList<string>? Outputs { get; init; }
}

/// <summary>The words of a fork's <c>join</c>; <see cref="Count"/> is written <c>{ "count": n }</c>.</summary>
public enum JoinKind
{
    All,
    Any,
    Count,
    None,
}

/// <summary><c>"join"</c>: <c>"all"</c>, <c>"any"</c>, <c>{ "count": n }</c> or <c>"none"</c>.</summary>
public sealed record Join
{
    private Join(JoinKind kind, int? count)
    {
        Kind = kind;
        Count = count;
    }

    public static Join All { get; } = new(JoinKind.All, null);

    public static Join Any { get; } = new(JoinKind.Any, null);

    public static Join None { get; } = new(JoinKind.None, null);

    public JoinKind Kind { get; }

    /// <summary>The number of branches to wait for; written only with <see cref="JoinKind.Count"/>.</summary>
    public int? Count { get; }

    /// <summary><c>{ "count": n }</c>. Any number is accepted here: its bounds are WF014.</summary>
    public static Join OfCount(int count) => new(JoinKind.Count, count);
}

/// <summary>The definition a call step starts, and what goes in and comes back.</summary>
public sealed record CallBlock
{
    /// <summary>The key of the called definition.</summary>
    public required string Definition { get; init; }

    public CallVersion? Version { get; init; }

    /// <summary>The variables the child starts with: a value for each variable key of the called definition.</summary>
    public OrderedMap<Value>? Input { get; init; }

    /// <summary>Variable keys of the called definition written to the parent as <c>calls.&lt;STEP&gt;.&lt;key&gt;</c> when the child ends.</summary>
    public ValueList<string>? Outputs { get; init; }

    /// <summary><see cref="Version"/>, <c>latest</c> when not written.</summary>
    public CallVersion EffectiveVersion => Version ?? CallVersion.Latest;
}

/// <summary><c>"version"</c> of a call: <c>"latest"</c> (the live version when the step is entered) or a pinned number.</summary>
public sealed record CallVersion
{
    private CallVersion(int? number) => Number = number;

    public static CallVersion Latest { get; } = new((int?)null);

    /// <summary>The pinned version number; null for <c>latest</c>.</summary>
    public int? Number { get; }

    public bool IsLatest => Number is null;

    /// <summary>A pinned version; an <see cref="ArgumentOutOfRangeException"/> below 1.</summary>
    public static CallVersion Of(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        return new CallVersion(number);
    }
}

/// <summary>The work a job step hands to a client system.</summary>
public sealed record JobBlock
{
    /// <summary>The job type, in the words of the client system that performs it: <c>&lt;owner&gt;.&lt;name&gt;</c> (WF001).</summary>
    public required string Type { get; init; }

    /// <summary>The input of the job: a value for each key.</summary>
    public OrderedMap<Value>? Input { get; init; }

    /// <summary>The variable key the result is written under.</summary>
    public string? ResultInto { get; init; }

    public int? Retries { get; init; }

    public DurationSpec? Backoff { get; init; }

    public DurationSpec? Timeout { get; init; }

    /// <summary><see cref="Retries"/>, or <paramref name="configured"/> (<c>Workflow:Jobs:DefaultRetries</c>) when not written.</summary>
    public int EffectiveRetries(int configured) => Retries ?? configured;

    /// <summary><see cref="Backoff"/>, or <paramref name="configured"/> (<c>Workflow:Jobs:DefaultBackoff</c>) as a literal when not written.</summary>
    public DurationSpec EffectiveBackoff(IsoPeriod configured) => Backoff ?? new LiteralDuration(configured);

    /// <summary><see cref="Timeout"/>, or <paramref name="configured"/> (<c>Workflow:Jobs:DefaultTimeout</c>) as a literal when not written.</summary>
    public DurationSpec EffectiveTimeout(IsoPeriod configured) => Timeout ?? new LiteralDuration(configured);
}
