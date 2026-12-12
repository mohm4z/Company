using System.Text.Json;
using Workflow.Domain.Data;
using Workflow.Domain.Rules;
using Codes = Workflow.Domain.Definitions.Validation.ValidationCodes;
using V = Workflow.Domain.Definitions.DefinitionVocabulary;

namespace Workflow.Domain.Definitions;

/// <summary>The rule language of §3.3 and the effects of §3.4: actor rules, conditions, values, durations, effects.</summary>
internal sealed partial class DefinitionReader
{
    private ActorRule? ReadActorRule(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Actor.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new ActorRule
        {
            Users = Optional(fields, V.Actor.Users, (users, usersPath) => ReadList(users, usersPath, ReadActorUser)),
            Groups = Optional(fields, V.Actor.Groups, (groups, groupsPath) => ReadList(groups, groupsPath, ReadGroup)),
            Scoped = OptionalBoolean(fields, V.Actor.Scoped),
            Permission = Optional(fields, V.Actor.Permission, ReadPermission),
            ManagerOf = Optional(fields, V.Actor.ManagerOf, ReadManagerOf),
            Starter = OptionalBoolean(fields, V.Actor.Starter),
            Holder = OptionalBoolean(fields, V.Actor.Holder),
        };
    }

    private ActorUser? ReadActorUser(JsonElement element, DefinitionPath path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = ReadText(element, path);
                if (text is null)
                {
                    return null;
                }

                if (!DefinitionFormats.TryNormalizeUserId(text, out var subject))
                {
                    Report(Codes.WF007, path, $"{Quote(text)} is not a user id: a GUID such as 3f2b6c1e-0d4a-4b8e-9c57-1a2b3c4d5e6f.");
                    return null;
                }

                return new LiteralUser(subject);

            case JsonValueKind.Object:
                return ReadReference(element, path) is { } field ? new ReferenceUser(field) : null;

            default:
                WrongKind(Codes.WF001, path, "a user id or { \"$\": \"<field>\" }", element);
                return null;
        }
    }

    private GroupRef? ReadGroup(JsonElement element, DefinitionPath path)
    {
        var text = ReadText(element, path);
        if (text is null)
        {
            return null;
        }

        if (!GroupRef.TryParse(text, out var group))
        {
            Report(Codes.WF001, path, $"{Quote(text)} is not a group: CODE, or source:CODE for a group of another client system.");
            return null;
        }

        return group;
    }

    private string? ReadPermission(JsonElement element, DefinitionPath path)
    {
        var text = ReadText(element, path);
        if (text is null)
        {
            return null;
        }

        if (!DefinitionFormats.IsPermissionCode(text))
        {
            Report(Codes.WF007, path, $"{Quote(text)} is not a permission code: Module.Resource.Action.");
            return null;
        }

        return text;
    }

    private ManagerOf? ReadManagerOf(JsonElement element, DefinitionPath path)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            return ReadSubject(element, path) is { } subject ? new ManagerOf { Of = subject } : null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            WrongKind(Codes.WF001, path, "\"starter\", \"holder\" or an object", element);
            return null;
        }

        var fields = ReadObject(element, path, V.ManagerOf.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var of = Required(fields, V.ManagerOf.Of, ReadSubject);
        var relation = OptionalText(fields, V.ManagerOf.Relation, TextFormat.Word);
        var source = OptionalText(fields, V.ManagerOf.Source, TextFormat.ClientCode);
        return of is null ? null : new ManagerOf { Of = of, Relation = relation, Source = source };
    }

    private ManagerOfSubject? ReadSubject(JsonElement element, DefinitionPath path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var word = ReadText(element, path);
                switch (word)
                {
                    case null:
                        return null;
                    case V.ManagerOf.Starter:
                        return ManagerOfSubject.Starter;
                    case V.ManagerOf.Holder:
                        return ManagerOfSubject.Holder;
                    default:
                        Report(Codes.WF001, path, $"{Quote(word)} is not one of: {V.ManagerOf.Starter}, {V.ManagerOf.Holder}.");
                        return null;
                }

            case JsonValueKind.Object:
                return ReadReference(element, path) is { } field ? new ReferenceSubject(field) : null;

            default:
                WrongKind(Codes.WF001, path, "\"starter\", \"holder\" or { \"$\": \"<field>\" }", element);
                return null;
        }
    }

    /// <summary><c>{ "$": "&lt;field&gt;" }</c> and nothing else.</summary>
    private FieldPath? ReadReference(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Forms.Reference, Codes.WF011);
        return fields is null ? null : Required(fields, V.Forms.ReferenceKey, ReadFieldPath, Codes.WF011);
    }

    private Condition? ReadCondition(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Condition.Vocabulary, Codes.WF011);
        if (fields is null)
        {
            return null;
        }

        var isFieldTest = fields.Has(V.Condition.Field) || fields.Has(V.Condition.Op) || fields.Has(V.Condition.Value) || fields.Has(V.Condition.ValueOf);
        var forms = (fields.Has(V.Condition.All) ? 1 : 0) + (fields.Has(V.Condition.Any) ? 1 : 0) + (fields.Has(V.Condition.Not) ? 1 : 0) + (isFieldTest ? 1 : 0);
        if (forms != 1)
        {
            Report(Codes.WF011, path, "A condition is exactly one of: all, any, not, or a field test (field, op, value or valueOf).");
            return null;
        }

        if (fields.TryGet(V.Condition.All, out var allOf))
        {
            return ReadList(allOf, path.Property(V.Condition.All), ReadCondition, Codes.WF011) is { } conditions ? new AllCondition(conditions) : null;
        }

        if (fields.TryGet(V.Condition.Any, out var anyOf))
        {
            return ReadList(anyOf, path.Property(V.Condition.Any), ReadCondition, Codes.WF011) is { } conditions ? new AnyCondition(conditions) : null;
        }

        if (fields.TryGet(V.Condition.Not, out var negated))
        {
            return ReadCondition(negated, path.Property(V.Condition.Not)) is { } condition ? new NotCondition(condition) : null;
        }

        return ReadFieldTest(fields, path);
    }

    private FieldCondition? ReadFieldTest(Fields fields, DefinitionPath path)
    {
        var field = Required(fields, V.Condition.Field, ReadFieldPath, Codes.WF011);
        var op = RequiredWord<ConditionOperator>(fields, V.Condition.Op, Codes.WF011);
        var value = Optional(fields, V.Condition.Value, (literal, literalPath) => ReadLiteral(literal, literalPath, Codes.WF011));
        var valueOf = Optional(fields, V.Condition.ValueOf, ReadFieldPath);

        if (op is { } known)
        {
            var hasValue = fields.Has(V.Condition.Value);
            var hasValueOf = fields.Has(V.Condition.ValueOf);
            if (FieldCondition.IsUnary(known))
            {
                if (hasValue)
                {
                    Report(Codes.WF011, path.Property(V.Condition.Value), $"The operator '{V.WordOf(known)}' takes no right side.");
                }

                if (hasValueOf)
                {
                    Report(Codes.WF011, path.Property(V.Condition.ValueOf), $"The operator '{V.WordOf(known)}' takes no right side.");
                }
            }
            else if (hasValue && hasValueOf)
            {
                Report(Codes.WF011, path, "The right side is 'value' or 'valueOf', not both.");
            }
            else if (!hasValue && !hasValueOf)
            {
                Report(Codes.WF011, path, $"The operator '{V.WordOf(known)}' needs a right side: 'value' or 'valueOf'.");
            }
        }

        return field is null || op is null ? null : new FieldCondition { Field = field, Op = op.Value, Value = value, ValueOf = valueOf };
    }

    /// <summary>A value of §3.3: a literal, <c>{ "$": "&lt;field&gt;" }</c> or <c>{ "$now": true }</c>.</summary>
    private Value? ReadValue(JsonElement element, DefinitionPath path)
    {
        if (element.ValueKind != JsonValueKind.Object || !HasReservedKey(element))
        {
            return ReadLiteral(element, path, Codes.WF011) is { } literal ? new LiteralValue(literal) : null;
        }

        if (!HasKey(element, V.Forms.NowKey))
        {
            return ReadReference(element, path) is { } field ? new ReferenceValue(field) : null;
        }

        var fields = ReadObject(element, path, V.Forms.Now, Codes.WF011);
        if (fields is null || !fields.TryGet(V.Forms.NowKey, out var now))
        {
            return null;
        }

        if (now.ValueKind != JsonValueKind.True)
        {
            Report(Codes.WF011, path.Property(V.Forms.NowKey), "The time of the trigger is written { \"$now\": true }.");
            return null;
        }

        return NowValue.Instance;
    }

    /// <summary>
    /// A literal: any JSON value. No map in it, at any depth, has a key that starts with <c>$</c>: such a key is
    /// reserved for the forms of a value, and a reference inside a literal would be stored as it is written, never read.
    /// </summary>
    private DataValue? ReadLiteral(JsonElement element, DefinitionPath path, string code)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                return DataValue.Null;

            case JsonValueKind.True:
                return DataValue.True;

            case JsonValueKind.False:
                return DataValue.False;

            case JsonValueKind.Number:
                return ReadNumber(element, path, code) is { } number ? new DataNumber(number) : null;

            case JsonValueKind.String:
                return ReadText(element, path, code) is { } text ? new DataText(text) : null;

            case JsonValueKind.Array:
                var items = new List<DataValue>(element.GetArrayLength());
                var complete = true;
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (IsFull)
                    {
                        return null;
                    }

                    if (ReadLiteral(item, path.Index(index++), code) is { } value)
                    {
                        items.Add(value);
                    }
                    else
                    {
                        complete = false;
                    }
                }

                return complete ? new DataList(items.ToValueList()) : null;

            case JsonValueKind.Object:
                return ReadLiteralMap(element, path, code);

            default:
                WrongKind(code, path, "a value", element);
                return null;
        }
    }

    private DataMap? ReadLiteralMap(JsonElement element, DefinitionPath path, string code)
    {
        var entries = ReadMap(element, path, code);
        if (entries is null)
        {
            return null;
        }

        var values = new List<KeyValuePair<string, DataValue>>(entries.Count);
        var complete = true;
        foreach (var entry in entries)
        {
            if (entry.Key.StartsWith(V.Forms.ReservedPrefix, StringComparison.Ordinal))
            {
                Report(Codes.WF011, entry.Path, "A key that starts with $ is reserved: a literal holds no reference.");
                complete = false;
            }

            if (ReadLiteral(entry.Value, entry.Path, code) is { } value)
            {
                values.Add(new KeyValuePair<string, DataValue>(entry.Key, value));
            }
            else
            {
                complete = false;
            }
        }

        return complete && !IsFull ? new DataMap(values.ToOrderedMap()) : null;
    }

    /// <summary>A duration of §3.2: an ISO-8601 text, <c>{ "setting": "key" }</c> or <c>{ "$": "&lt;field&gt;" }</c>.</summary>
    private DurationSpec? ReadDuration(JsonElement element, DefinitionPath path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = ReadText(element, path, Codes.WF011);
                if (text is null)
                {
                    return null;
                }

                if (!IsoPeriod.TryParse(text, out var period))
                {
                    Report(Codes.WF011, path, $"{Quote(text)} is not an ISO-8601 duration such as P2D, PT30M or P1DT4H.");
                    return null;
                }

                return new LiteralDuration(period);

            case JsonValueKind.Object when HasKey(element, V.Forms.ReferenceKey):
                return ReadReference(element, path) is { } field ? new ReferenceDuration(field) : null;

            case JsonValueKind.Object:
                var fields = ReadObject(element, path, V.Forms.Setting, Codes.WF011);
                if (fields is null)
                {
                    return null;
                }

                return RequiredText(fields, V.Forms.SettingKey, TextFormat.SettingKey, Codes.WF011) is { } key ? new SettingDuration(key) : null;

            default:
                WrongKind(Codes.WF011, path, "a duration (an ISO-8601 text, { \"setting\": \"key\" } or { \"$\": \"<field>\" })", element);
                return null;
        }
    }

    private ValueList<Effect>? ReadEffects(JsonElement element, DefinitionPath path) => ReadList(element, path, ReadEffect);

    private Effect? ReadEffect(JsonElement element, DefinitionPath path)
    {
        const string code = Codes.WF013;
        var fields = ReadObject(element, path, V.Effect.Vocabulary, code);
        if (fields is null || RequiredWord<EffectKind>(fields, V.Effect.Do, code) is not { } kind)
        {
            return null;
        }

        var parameters = V.Effect.Of(kind);
        foreach (var property in V.Effect.Vocabulary.Properties)
        {
            if (property != V.Effect.Do && fields.Has(property) && !parameters.Has(property))
            {
                Report(code, path.Property(property), $"The effect '{V.WordOf(kind)}' has no parameter '{property}'.");
            }
        }

        switch (kind)
        {
            case EffectKind.SetVariables:
                var set = Required(fields, V.Effect.Set, (map, mapPath) => ReadMapOf<Value>(map, mapPath, TextFormat.VariableKey, ReadValue, code), code);
                return set is null ? null : new SetVariablesEffect { Set = set };

            case EffectKind.Increment:
                var variable = RequiredText(fields, V.Effect.Variable, TextFormat.VariableKey, code);
                var by = OptionalNumber(fields, V.Effect.By, code);
                return variable is null ? null : new IncrementEffect { Variable = variable, By = by };

            case EffectKind.Decide:
                var decision = RequiredText(fields, V.Effect.Decision, TextFormat.Code, code);
                var into = RequiredText(fields, V.Effect.Into, TextFormat.VariableKey, code);
                return decision is null || into is null ? null : new DecideEffect { Decision = decision, Into = into };

            case EffectKind.SetPriority:
                var value = Required(fields, V.Effect.Value, ReadValue, code);
                return value is null ? null : new SetPriorityEffect { Value = value };

            case EffectKind.RaiseSignal:
                var type = RequiredText(fields, V.Effect.Type, TextFormat.Word, code);
                var payload = Required(fields, V.Effect.Payload, (map, mapPath) => ReadMapOf<Value>(map, mapPath, TextFormat.Word, ReadValue, code), code);
                return type is null || payload is null ? null : new RaiseSignalEffect { Type = type, Payload = payload };

            case EffectKind.Notify:
                var to = Required(fields, V.Effect.To, ReadActorRule, code);
                var template = RequiredText(fields, V.Effect.Template, TextFormat.Word, code);
                return to is null || template is null ? null : new NotifyEffect { To = to, Template = template };

            default:
                return null;
        }
    }

    private static bool HasReservedKey(JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (JsonText.TryGetName(property, out var name) && name.StartsWith(V.Forms.ReservedPrefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasKey(JsonElement element, string key)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (JsonText.TryGetName(property, out var name) && name == key)
            {
                return true;
            }
        }

        return false;
    }
}
