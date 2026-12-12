using System.Globalization;
using Workflow.Domain.Data;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Engine;

/// <summary>What a rule can read while it is evaluated.</summary>
public sealed class RuleScope
{
    public required OrderedMap<DataValue> Vars { get; init; }

    /// <summary>`case.*`: id, businessKey, scope, priority, starter, startedAt.</summary>
    public required DataValue Case { get; init; }

    /// <summary>`actor.*`: id, kind, groups; null when no person acts.</summary>
    public DataValue? Actor { get; init; }

    public required DateTime Now { get; init; }

    /// <summary>`job.*`: `result` and `errorCode` of the job whose answer is being applied; null at any other time.</summary>
    public DataValue? Job { get; init; }

    /// <summary>`step.*`: `enteredAt`, and `votes` by transition while the vote that decides the step is applied.</summary>
    public DataValue? Step { get; init; }

    /// <summary>`message.*`: the payload of the message being applied.</summary>
    public DataValue? Message { get; init; }

    /// <summary>`branches.*`: what the branches of the forks of the case reported.</summary>
    public DataValue? Branches { get; init; }

    /// <summary>`calls.*`: what the called cases reported.</summary>
    public DataValue? Calls { get; init; }

    /// <summary>`settings.*`: the settings the definition reads, by key (a key may have dots of its own).</summary>
    public IReadOnlyDictionary<string, DataValue>? Settings { get; init; }
}

/// <summary>Conditions, values and decision tables over case data. Pure.</summary>
public static class RuleEvaluator
{
    public static string Stamp(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The value a field reference names; null when nothing is there.</summary>
    public static DataValue? Read(FieldPath path, RuleScope scope)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(scope);
        var value = path.Root switch
        {
            FieldRoot.Vars => new DataMap(scope.Vars).Find(path.Segments),
            FieldRoot.Case => scope.Case.Find(path.Segments),
            FieldRoot.Actor => scope.Actor?.Find(path.Segments),
            FieldRoot.Job => scope.Job?.Find(path.Segments),
            FieldRoot.Step => scope.Step?.Find(path.Segments),
            FieldRoot.Message => scope.Message?.Find(path.Segments),
            FieldRoot.Branches => scope.Branches?.Find(path.Segments),
            FieldRoot.Calls => scope.Calls?.Find(path.Segments),
            FieldRoot.Settings => scope.Settings?.GetValueOrDefault(string.Join('.', path.Segments)),
            FieldRoot.Now => DataValue.Of(Stamp(scope.Now)),
            _ => null,
        };
        return value is null or DataNull ? null : value;
    }

    public static DataValue Resolve(Value value, RuleScope scope) => value switch
    {
        LiteralValue literal => literal.Literal,
        ReferenceValue reference => Read(reference.Path, scope) ?? DataValue.Null,
        NowValue => DataValue.Of(Stamp(scope.Now)),
        _ => DataValue.Null,
    };

    /// <summary>True when the condition holds; no condition always holds.</summary>
    public static bool Holds(Condition? condition, RuleScope scope) => condition switch
    {
        null => true,
        AllCondition all => all.Conditions.All(inner => Holds(inner, scope)),
        AnyCondition any => any.Conditions.Any(inner => Holds(inner, scope)),
        NotCondition not => !Holds(not.Condition, scope),
        FieldCondition field => Test(field, scope),
        _ => false,
    };

    /// <summary>The outputs of the first rule that holds, or the table's default.</summary>
    public static OrderedMap<DataValue> Decide(DecisionTable table, RuleScope scope)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table.Rules.FirstOrDefault(rule => Holds(rule.When, scope))?.Then ?? table.Default;
    }

    private static bool Test(FieldCondition field, RuleScope scope)
    {
        var left = Read(field.Field, scope);
        if (field.Op == ConditionOperator.Exists)
        {
            return left is not null;
        }

        if (field.Op == ConditionOperator.Empty)
        {
            return left is null or DataText { Value.Length: 0 } or DataList { Items.Count: 0 } or DataMap { Entries.Count: 0 };
        }

        var right = field.ValueOf is { } other ? Read(other, scope) : field.Value is null or DataNull ? null : field.Value;
        return field.Op switch
        {
            ConditionOperator.Eq => Equals(left, right),
            ConditionOperator.Ne => !Equals(left, right),
            ConditionOperator.Gt => Compare(left, right) > 0,
            ConditionOperator.Gte => Compare(left, right) >= 0,
            ConditionOperator.Lt => Compare(left, right) < 0,
            ConditionOperator.Lte => Compare(left, right) <= 0,
            ConditionOperator.In => left is not null && right is DataList list && list.Items.Contains(left),
            ConditionOperator.Nin => !(left is not null && right is DataList list && list.Items.Contains(left)),
            ConditionOperator.Contains => (left, right) switch
            {
                (DataText text, DataText part) => text.Value.Contains(part.Value, StringComparison.Ordinal),
                (DataList list, not null) => list.Items.Contains(right),
                _ => false,
            },
            ConditionOperator.StartsWith => left is DataText text && right is DataText prefix && text.Value.StartsWith(prefix.Value, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>Numbers by value, texts by ordinal order (ISO dates sort as dates); anything else does not compare.</summary>
    private static int? Compare(DataValue? left, DataValue? right) => (left, right) switch
    {
        (DataNumber a, DataNumber b) => a.Value.CompareTo(b.Value),
        (DataText a, DataText b) => Math.Sign(string.CompareOrdinal(a.Value, b.Value)),
        _ => null,
    };
}
