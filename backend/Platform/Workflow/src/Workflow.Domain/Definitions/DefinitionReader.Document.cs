using System.Text.Json;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;
using Codes = Workflow.Domain.Definitions.Validation.ValidationCodes;
using V = Workflow.Domain.Definitions.DefinitionVocabulary;

namespace Workflow.Domain.Definitions;

/// <summary>The document of §3.1, its steps (§3.2) and its transitions (§3.4).</summary>
internal sealed partial class DefinitionReader
{
    public DefinitionDocument? ReadDocument(JsonElement root)
    {
        var path = DefinitionPath.Root;
        if (IsOfAnotherSchemaVersion(root))
        {
            // Nothing else is read: the properties of another version are not errors of this one.
            Report(
                Codes.WF001,
                path.Property(V.Document.SchemaVersion),
                $"The schema version is not supported: this service reads version {DefinitionDocument.CurrentSchemaVersion}.");
            return null;
        }

        var fields = ReadObject(root, path, V.Document.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var document = new DefinitionDocument
        {
            SchemaVersion = RequiredInteger(fields, V.Document.SchemaVersion).GetValueOrDefault(),
            Key = RequiredText(fields, V.Document.Key, TextFormat.DefinitionKey)!,
            Owner = RequiredText(fields, V.Document.Owner, TextFormat.ClientCode)!,
            Name = Required(fields, V.Document.Name, ReadBilingual)!,
            CaseTitle = Optional(fields, V.Document.CaseTitle, ReadTitle),
            Calendar = OptionalText(fields, V.Document.Calendar, TextFormat.Word),
            Access = Optional(fields, V.Document.Access, ReadAccess),
            Variables = Optional(fields, V.Document.Variables, (map, mapPath) => ReadMapOf<VariableDeclaration>(map, mapPath, TextFormat.VariableKey, ReadVariable)),
            Queues = Optional(fields, V.Document.Queues, (list, listPath) => ReadList(list, listPath, ReadQueue)),
            ReasonLists = Optional(fields, V.Document.ReasonLists, (map, mapPath) => ReadMapOf<ValueList<Reason>>(map, mapPath, TextFormat.Code, ReadReasons)),
            Decisions = Optional(fields, V.Document.Decisions, (list, listPath) => ReadList(list, listPath, ReadDecision)),
            Messages = Optional(fields, V.Document.Messages, (list, listPath) => ReadList(list, listPath, ReadMessage)),
            Steps = Required(fields, V.Document.Steps, (list, listPath) => ReadList(list, listPath, ReadStep))!,
            Transitions = Required(fields, V.Document.Transitions, (list, listPath) => ReadList(list, listPath, ReadTransition))!,
            Layout = Optional(fields, V.Document.Layout, ReadLayout),
        };

        return HasFindings ? null : document;
    }

    private static bool IsOfAnotherSchemaVersion(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var property in root.EnumerateObject())
        {
            if (JsonText.TryGetName(property, out var name) && name == V.Document.SchemaVersion)
            {
                return property.Value.ValueKind == JsonValueKind.Number
                    && !(property.Value.TryGetDecimal(out var version) && DefinitionDocument.SupportedSchemaVersions.Any(supported => supported == version));
            }
        }

        return false;
    }

    private BilingualText? ReadBilingual(JsonElement element, DefinitionPath path) => ReadBilingual(element, path, isTitle: false);

    /// <summary>A name whose two texts may hold placeholders: <c>caseTitle</c> and a task's <c>title</c>.</summary>
    private BilingualText? ReadTitle(JsonElement element, DefinitionPath path) => ReadBilingual(element, path, isTitle: true);

    private BilingualText? ReadBilingual(JsonElement element, DefinitionPath path, bool isTitle)
    {
        var fields = ReadObject(element, path, V.Bilingual.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var en = ReadLanguage(fields, V.Bilingual.En, isTitle);
        var ar = ReadLanguage(fields, V.Bilingual.Ar, isTitle);
        return en is null || ar is null ? null : new BilingualText(en, ar);
    }

    private string? ReadLanguage(Fields fields, string name, bool isTitle)
    {
        var text = RequiredText(fields, name, TextFormat.DisplayText);
        if (text is null || !isTitle || TitleTemplate.TryParse(text, out _))
        {
            return text;
        }

        Report(
            Codes.WF010,
            fields.Path.Property(name),
            "A placeholder is a field reference between braces, such as {vars.reference}; a brace stands nowhere else in a title.");
        return null;
    }

    private DefinitionAccess? ReadAccess(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Access.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new DefinitionAccess
        {
            Start = Optional(fields, V.Access.Start, ReadActorRule),
            Read = Optional(fields, V.Access.Read, ReadActorRule),
            Administer = Optional(fields, V.Access.Administer, ReadActorRule),
            Clients = Optional(fields, V.Access.Clients, (list, listPath) => ReadTexts(list, listPath, TextFormat.ClientCode)),
        };
    }

    private VariableDeclaration? ReadVariable(JsonElement element, DefinitionPath path) => ReadVariable(element, path, Codes.WF001);

    /// <summary>A field of a message payload: the grammar of a variable, and every finding in it is WF019.</summary>
    private VariableDeclaration? ReadPayloadField(JsonElement element, DefinitionPath path) => ReadVariable(element, path, Codes.WF019);

    private VariableDeclaration? ReadVariable(JsonElement element, DefinitionPath path, string code)
    {
        var fields = ReadObject(element, path, V.Variable.Vocabulary, code);
        if (fields is null)
        {
            return null;
        }

        return new VariableDeclaration
        {
            Type = RequiredWord<VariableType>(fields, V.Variable.Type, code).GetValueOrDefault(),
            Required = OptionalBoolean(fields, V.Variable.Required, code),
            Min = OptionalNumber(fields, V.Variable.Min, code),
            Max = OptionalNumber(fields, V.Variable.Max, code),
            MaxLength = OptionalLength(fields, V.Variable.MaxLength, code),
            Enum = Optional(fields, V.Variable.Enum, (list, listPath) => ReadList(list, listPath, (item, itemPath) => ReadLiteral(item, itemPath, code), code)),
            Sensitive = OptionalBoolean(fields, V.Variable.Sensitive, code),
        };
    }

    private int? OptionalLength(Fields fields, string name, string code = Codes.WF001)
    {
        var length = OptionalInteger(fields, name, code);
        if (length < 0)
        {
            Report(code, fields.Path.Property(name), "A length is 0 or more.");
        }

        return length;
    }

    private QueueDeclaration? ReadQueue(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Queue.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var capacity = OptionalInteger(fields, V.Queue.CapacityPerPerson);
        if (capacity < 1)
        {
            Report(Codes.WF016, path.Property(V.Queue.CapacityPerPerson), "A capacity is 1 or more; leave it out for no limit.");
        }

        return new QueueDeclaration
        {
            Code = RequiredText(fields, V.Queue.Code, TextFormat.Code)!,
            Name = Required(fields, V.Queue.Name, ReadBilingual)!,
            Audience = Required(fields, V.Queue.Audience, ReadActorRule)!,
            Distribution = OptionalWord<QueueDistribution>(fields, V.Queue.Distribution),
            CapacityPerPerson = capacity,
            ReturnAfterAbsence = Optional(fields, V.Queue.ReturnAfterAbsence, ReadDuration),
        };
    }

    private ValueList<Reason>? ReadReasons(JsonElement element, DefinitionPath path) => ReadList(element, path, ReadReason);

    private Reason? ReadReason(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Reason.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var code = RequiredText(fields, V.Reason.Code, TextFormat.Code);
        var name = Required(fields, V.Reason.Name, ReadBilingual);
        return code is null || name is null ? null : new Reason(code, name);
    }

    private DecisionTable? ReadDecision(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Decision.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new DecisionTable
        {
            Code = RequiredText(fields, V.Decision.Code, TextFormat.Code)!,
            HitPolicy = RequiredWord<HitPolicy>(fields, V.Decision.HitPolicy).GetValueOrDefault(),
            Rules = Required(fields, V.Decision.Rules, (list, listPath) => ReadList(list, listPath, ReadDecisionRule))!,
            Default = Required(fields, V.Decision.Default, ReadOutputs, Codes.WF017)!,
        };
    }

    private DecisionRule? ReadDecisionRule(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.DecisionRule.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new DecisionRule
        {
            When = Required(fields, V.DecisionRule.When, ReadCondition)!,
            Then = Required(fields, V.DecisionRule.Then, ReadOutputs)!,
        };
    }

    /// <summary>The outputs of a decision: a literal for each key. A key is one a field reference can name (<c>vars.level.route</c>).</summary>
    private OrderedMap<DataValue>? ReadOutputs(JsonElement element, DefinitionPath path) =>
        ReadMapOf<DataValue>(element, path, TextFormat.Segment, (literal, literalPath) => ReadLiteral(literal, literalPath, Codes.WF001));

    private MessageDeclaration? ReadMessage(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Message.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new MessageDeclaration
        {
            Name = RequiredText(fields, V.Message.Name, TextFormat.MessageName)!,
            Payload = Optional(fields, V.Message.Payload, (map, mapPath) => ReadMapOf<VariableDeclaration>(map, mapPath, TextFormat.VariableKey, ReadPayloadField, Codes.WF019)),
            WhenNotAwaited = OptionalWord<WhenNotAwaited>(fields, V.Message.WhenNotAwaited),
            KeepFor = Optional(fields, V.Message.KeepFor, ReadDuration),
            Starts = Optional(fields, V.Message.Starts, ReadStarts),
        };
    }

    private MessageStarts? ReadStarts(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.MessageStarts.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new MessageStarts
        {
            Variables = Optional(fields, V.MessageStarts.Variables, (map, mapPath) => ReadMapOf<Value>(map, mapPath, TextFormat.VariableKey, ReadValue)),
        };
    }

    private Step? ReadStep(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Step.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var kind = RequiredWord<StepKind>(fields, V.Step.Kind);
        if (kind is { } known)
        {
            // A step carries the blocks of its own kind and no other.
            var own = V.Step.Of(known);
            foreach (var property in V.Step.Vocabulary.Properties)
            {
                if (fields.Has(property) && !own.Has(property) && !V.Step.Common.Contains(property))
                {
                    Report(Codes.WF001, path.Property(property), $"A step of kind '{V.WordOf(known)}' has no '{property}'.");
                }
            }

            foreach (var property in own.Required)
            {
                if (!fields.Has(property))
                {
                    Report(Codes.WF001, path.Property(property), $"A step of kind '{V.WordOf(known)}' needs '{property}'.");
                }
            }
        }

        return new Step
        {
            Code = RequiredText(fields, V.Step.Code, TextFormat.Code)!,
            Kind = kind.GetValueOrDefault(),
            Name = Required(fields, V.Step.Name, ReadBilingual)!,
            OnEnter = Optional(fields, V.Step.OnEnter, ReadEffects),
            OnExit = Optional(fields, V.Step.OnExit, ReadEffects),
            Task = Optional(fields, V.Step.Task, ReadTask),
            Job = Optional(fields, V.Step.Job, ReadJob),
            Branches = Optional(fields, V.Step.Branches, (list, listPath) => ReadList(list, listPath, ReadBranch)),
            Join = Optional(fields, V.Step.Join, ReadJoin),
            EndEarlyOn = Optional(fields, V.Step.EndEarlyOn, (list, listPath) => ReadTexts(list, listPath, TextFormat.Word)),
            Call = Optional(fields, V.Step.Call, ReadCall),
            Outcome = OptionalText(fields, V.Step.Outcome, TextFormat.Word),
        };
    }

    private TaskBlock? ReadTask(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Task.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new TaskBlock
        {
            Title = Required(fields, V.Task.Title, ReadTitle)!,
            Queue = OptionalText(fields, V.Task.Queue, TextFormat.Code),
            Actors = Optional(fields, V.Task.Actors, ReadActorRule),
            Assignment = OptionalWord<TaskAssignment>(fields, V.Task.Assignment),
            RetainFrom = OptionalText(fields, V.Task.RetainFrom, TextFormat.Code),
            HolderOnly = OptionalBoolean(fields, V.Task.HolderOnly),
            Multi = Optional(fields, V.Task.Multi, ReadMulti),
            Sla = Optional(fields, V.Task.Sla, ReadDuration),
            SlaFrom = OptionalWord<SlaFrom>(fields, V.Task.SlaFrom),
            BusinessTime = OptionalBoolean(fields, V.Task.BusinessTime),
            Escalation = Optional(fields, V.Task.Escalation, (list, listPath) => ReadList(list, listPath, ReadEscalation)),
            Fallback = Optional(fields, V.Task.Fallback, ReadActorRule),
        };
    }

    private MultiBlock? ReadMulti(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Multi.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new MultiBlock
        {
            Mode = RequiredWord<MultiMode>(fields, V.Multi.Mode).GetValueOrDefault(),
            Completion = Required(fields, V.Multi.Completion, (map, mapPath) => ReadMapOf<CompletionRule>(map, mapPath, TextFormat.Code, ReadCompletionRule))!,
        };
    }

    private CompletionRule? ReadCompletionRule(JsonElement element, DefinitionPath path)
    {
        const string expected = "\"any\", \"all\" or { \"count\": n }";
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var word = ReadText(element, path);
                if (word is null)
                {
                    return null;
                }

                if (V.TryRead<CompletionKind>(word, out var kind) && kind != CompletionKind.Count)
                {
                    return kind == CompletionKind.Any ? CompletionRule.Any : CompletionRule.All;
                }

                Report(Codes.WF001, path, $"{Quote(word)} is not a completion rule: {expected}.");
                return null;

            case JsonValueKind.Object:
                return ReadCount(element, path) is { } count ? CompletionRule.OfCount(count) : null;

            default:
                WrongKind(Codes.WF001, path, expected, element);
                return null;
        }
    }

    private Join? ReadJoin(JsonElement element, DefinitionPath path)
    {
        const string expected = "\"all\", \"any\", \"none\" or { \"count\": n }";
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var word = ReadText(element, path);
                if (word is null)
                {
                    return null;
                }

                if (V.TryRead<JoinKind>(word, out var kind) && kind != JoinKind.Count)
                {
                    return kind switch
                    {
                        JoinKind.All => Join.All,
                        JoinKind.Any => Join.Any,
                        _ => Join.None,
                    };
                }

                Report(Codes.WF001, path, $"{Quote(word)} is not a join: {expected}.");
                return null;

            case JsonValueKind.Object:
                return ReadCount(element, path) is { } count ? Join.OfCount(count) : null;

            default:
                WrongKind(Codes.WF001, path, expected, element);
                return null;
        }
    }

    /// <summary><c>{ "count": n }</c> and nothing else. Any whole number is read: its bounds are WF014 and WF015.</summary>
    private int? ReadCount(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Forms.Count);
        return fields is null ? null : RequiredInteger(fields, V.Forms.CountKey);
    }

    private EscalationEntry? ReadEscalation(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Escalation.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var action = RequiredWord<EscalationAction>(fields, V.Escalation.Action);
        if (action is { } known)
        {
            // An entry carries the properties of its own action and no other.
            var own = V.Escalation.Of(known);
            foreach (var property in V.Escalation.Vocabulary.Properties)
            {
                if (fields.Has(property) && !own.Has(property) && !V.Escalation.Common.Contains(property))
                {
                    Report(Codes.WF001, path.Property(property), $"An entry of action '{V.WordOf(known)}' has no '{property}'.");
                }
            }

            foreach (var property in own.Required)
            {
                if (!fields.Has(property))
                {
                    var code = known == EscalationAction.Notify && property == V.Escalation.Template ? Codes.WF020 : Codes.WF001;
                    Report(code, path.Property(property), $"An entry of action '{V.WordOf(known)}' needs '{property}'.");
                }
            }
        }

        return new EscalationEntry
        {
            After = Required(fields, V.Escalation.After, ReadDuration)!,
            Action = action.GetValueOrDefault(),
            To = Optional(fields, V.Escalation.To, ReadActorRule),
            Template = OptionalText(fields, V.Escalation.Template, TextFormat.Word),
            Transition = OptionalText(fields, V.Escalation.Transition, TextFormat.Code),
        };
    }

    private JobBlock? ReadJob(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Job.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var retries = OptionalInteger(fields, V.Job.Retries);
        if (retries < 0)
        {
            Report(Codes.WF001, path.Property(V.Job.Retries), "The number of retries is 0 or more.");
        }

        return new JobBlock
        {
            Type = RequiredText(fields, V.Job.Type, TextFormat.Word)!,
            Input = Optional(fields, V.Job.Input, (map, mapPath) => ReadMapOf<Value>(map, mapPath, TextFormat.Word, ReadValue)),
            ResultInto = OptionalText(fields, V.Job.ResultInto, TextFormat.VariableKey),
            Retries = retries,
            Backoff = Optional(fields, V.Job.Backoff, ReadDuration),
            Timeout = Optional(fields, V.Job.Timeout, ReadDuration),
        };
    }

    private ForkBranch? ReadBranch(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Branch.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new ForkBranch
        {
            Code = RequiredText(fields, V.Branch.Code, TextFormat.Code)!,
            Start = RequiredText(fields, V.Branch.Start, TextFormat.Code)!,
            Outputs = Optional(fields, V.Branch.Outputs, (list, listPath) => ReadTexts(list, listPath, TextFormat.VariableKey, Codes.WF014)),
        };
    }

    private CallBlock? ReadCall(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Call.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new CallBlock
        {
            Definition = RequiredText(fields, V.Call.Definition, TextFormat.DefinitionKey)!,
            Version = Optional(fields, V.Call.Version, ReadCallVersion),
            Input = Optional(fields, V.Call.Input, (map, mapPath) => ReadMapOf<Value>(map, mapPath, TextFormat.VariableKey, ReadValue)),
            Outputs = Optional(fields, V.Call.Outputs, (list, listPath) => ReadTexts(list, listPath, TextFormat.VariableKey, Codes.WF014)),
        };
    }

    private CallVersion? ReadCallVersion(JsonElement element, DefinitionPath path)
    {
        const string expected = "\"latest\" or a version number";
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var word = ReadText(element, path);
                if (word is null)
                {
                    return null;
                }

                if (word == V.Call.Latest)
                {
                    return CallVersion.Latest;
                }

                Report(Codes.WF001, path, $"{Quote(word)} is not a version: {expected}.");
                return null;

            case JsonValueKind.Number:
                if (ReadInteger(element, path) is not { } number)
                {
                    return null;
                }

                if (number < 1)
                {
                    Report(Codes.WF001, path, "A version number is 1 or more.");
                    return null;
                }

                return CallVersion.Of(number);

            default:
                WrongKind(Codes.WF001, path, expected, element);
                return null;
        }
    }

    private Transition? ReadTransition(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Transition.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var trigger = RequiredWord<TransitionTrigger>(fields, V.Transition.Trigger);
        if (trigger is { } known)
        {
            foreach (var (property, only) in V.Transition.OnlyOn)
            {
                if (fields.Has(property) && only != known)
                {
                    Report(Codes.WF001, path.Property(property), $"Only a transition of trigger '{V.WordOf(only)}' has '{property}'.");
                }
            }

            if (known == TransitionTrigger.Manual && !fields.Has(V.Transition.Name))
            {
                Report(Codes.WF001, path.Property(V.Transition.Name), "A manual transition needs a name.");
            }

            if (known == TransitionTrigger.Message && !fields.Has(V.Transition.Message))
            {
                Report(Codes.WF019, path.Property(V.Transition.Message), "A message transition names its message.");
            }
        }

        return new Transition
        {
            Code = RequiredText(fields, V.Transition.Code, TextFormat.Code)!,
            From = RequiredText(fields, V.Transition.From, TextFormat.Code)!,
            To = RequiredText(fields, V.Transition.To, TextFormat.Code)!,
            Trigger = trigger.GetValueOrDefault(),
            Order = RequiredInteger(fields, V.Transition.Order).GetValueOrDefault(),
            Name = Optional(fields, V.Transition.Name, ReadBilingual),
            On = OptionalWord<TransitionOn>(fields, V.Transition.On),
            Condition = Optional(fields, V.Transition.Condition, ReadCondition),
            Rights = Optional(fields, V.Transition.Rights, ReadRights),
            Form = Optional(fields, V.Transition.Form, (list, listPath) => ReadList(list, listPath, ReadFormField)),
            RequiresComment = OptionalBoolean(fields, V.Transition.RequiresComment),
            RequiresReason = OptionalBoolean(fields, V.Transition.RequiresReason),
            ReasonList = OptionalText(fields, V.Transition.ReasonList, TextFormat.Code),
            Effects = Optional(fields, V.Transition.Effects, ReadEffects),
            Wait = Optional(fields, V.Transition.Wait, ReadDuration),
            BusinessTime = OptionalBoolean(fields, V.Transition.BusinessTime),
            Message = OptionalText(fields, V.Transition.Message, TextFormat.MessageName),
            ErrorCode = OptionalText(fields, V.Transition.ErrorCode, TextFormat.Word),
        };
    }

    private TransitionRights? ReadRights(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.Rights.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new TransitionRights
        {
            Allow = Optional(fields, V.Rights.Allow, ReadActorRule),
            NotStarter = OptionalBoolean(fields, V.Rights.NotStarter),
            NotActorOf = Optional(fields, V.Rights.NotActorOf, (list, listPath) => ReadTexts(list, listPath, TextFormat.Code)),
        };
    }

    private FormField? ReadFormField(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.FormField.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        return new FormField
        {
            Key = RequiredText(fields, V.FormField.Key, TextFormat.VariableKey)!,
            Label = Required(fields, V.FormField.Label, ReadBilingual)!,
            Type = RequiredWord<FormFieldType>(fields, V.FormField.Type).GetValueOrDefault(),
            Required = OptionalBoolean(fields, V.FormField.Required),
            Min = OptionalNumber(fields, V.FormField.Min),
            Max = OptionalNumber(fields, V.FormField.Max),
            MaxLength = OptionalLength(fields, V.FormField.MaxLength),
            Options = Optional(fields, V.FormField.Options, (list, listPath) => ReadList(list, listPath, ReadFormOption)),
        };
    }

    private FormOption? ReadFormOption(JsonElement element, DefinitionPath path)
    {
        var fields = ReadObject(element, path, V.FormOption.Vocabulary);
        if (fields is null)
        {
            return null;
        }

        var value = Required(fields, V.FormOption.Value, (literal, literalPath) => ReadLiteral(literal, literalPath, Codes.WF001));
        var label = Required(fields, V.FormOption.Label, ReadBilingual);
        return value is null || label is null ? null : new FormOption(value, label);
    }

    /// <summary><c>layout</c> is free-form: any JSON value, read as it is written.</summary>
    private DataValue? ReadLayout(JsonElement element, DefinitionPath path)
    {
        if (DataValue.TryFromJson(element, out var layout, out var error))
        {
            return layout;
        }

        Report(Codes.WF001, path, error);
        return null;
    }
}
