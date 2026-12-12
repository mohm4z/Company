using Workflow.Domain.Data;

namespace Workflow.Domain.Rules;

/// <summary>The closed operator set of a field test (docs/plans/WORKFLOW-PLAN.md §3.3), in the plan's words.</summary>
public enum ConditionOperator
{
    Eq,
    Ne,
    Gt,
    Gte,
    Lt,
    Lte,
    In,
    Nin,
    Contains,
    StartsWith,
    Exists,
    Empty,
}

/// <summary>
/// A condition of §3.3 as it is written: <see cref="AllCondition"/>, <see cref="AnyCondition"/>,
/// <see cref="NotCondition"/> or <see cref="FieldCondition"/>. Syntax only; evaluating it is not done here.
/// </summary>
public abstract record Condition
{
    private protected Condition()
    {
    }
}

/// <summary><c>{ "all": [ … ] }</c>: every condition of the list.</summary>
public sealed record AllCondition(ValueList<Condition> Conditions) : Condition;

/// <summary><c>{ "any": [ … ] }</c>: one condition of the list at least.</summary>
public sealed record AnyCondition(ValueList<Condition> Conditions) : Condition;

/// <summary><c>{ "not": { … } }</c>.</summary>
public sealed record NotCondition(Condition Condition) : Condition;

/// <summary>
/// <c>{ "field": "vars.amount", "op": "gt", "value": 1000 }</c>: one field tested with one operator. The right side is
/// <see cref="Value"/> (a literal) or <see cref="ValueOf"/> (another field), never both; <c>exists</c> and <c>empty</c>
/// have none. A null <see cref="Value"/> means "not written": the literal null is <see cref="DataValue.Null"/>.
/// </summary>
public sealed record FieldCondition : Condition
{
    public required FieldPath Field { get; init; }

    public required ConditionOperator Op { get; init; }

    public DataValue? Value { get; init; }

    public FieldPath? ValueOf { get; init; }

    /// <summary>True for the two operators that take no right side: <c>exists</c> and <c>empty</c>.</summary>
    public static bool IsUnary(ConditionOperator op) => op is ConditionOperator.Exists or ConditionOperator.Empty;
}
