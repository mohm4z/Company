using System.Text.Json;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;
using V = Workflow.Domain.Definitions.DefinitionVocabulary;

namespace Workflow.Domain.Definitions;

/// <summary>
/// Writes a definition document as canonical JSON: the one text of a document, whatever text it was read from.
/// The properties of an object stand in the sequence of <see cref="DefinitionVocabulary"/> (that of the plan's
/// examples); the keys of a map (variables, reason lists, a completion, a payload, an input, the outputs of a decision,
/// a literal, the layout) stand in ordinal sequence; a number has one spelling (100000, never 100000.0 or 1e5); a
/// duration has one spelling (<c>PT1H30M</c>, never <c>PT90M</c>); a property that is not written is left out; Arabic
/// is written as it is, not escaped. <c>DefinitionParser.Parse(Serialize(d)).Document</c> equals <c>d</c> for every
/// document the parser gave.
/// </summary>
public static class DefinitionSerializer
{
    /// <summary>The canonical text on one line, with the layout.</summary>
    public static string Serialize(DefinitionDocument document) => Serialize(document, indented: false);

    /// <summary>The canonical text; <paramref name="indented"/> writes one property a line (two spaces, line feeds) for people to read.</summary>
    public static string Serialize(DefinitionDocument document, bool indented) => Write(document, indented, withLayout: true);

    /// <summary>The canonical text on one line without <c>layout</c>: the text <see cref="DefinitionHash"/> hashes and a diff compares.</summary>
    public static string SerializeWithoutLayout(DefinitionDocument document) => Write(document, indented: false, withLayout: false);

    private static string Write(DefinitionDocument document, bool indented, bool withLayout)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonText.Write(writer => new DefinitionWriter(writer).Write(document, withLayout), indented);
    }

    /// <summary>One method for each object of the language. An object gives its members in any sequence: the vocabulary places them.</summary>
    private sealed class DefinitionWriter(Utf8JsonWriter writer)
    {
        public void Write(DefinitionDocument document, bool withLayout) => Object(
            V.Document.Vocabulary,
            Integer(V.Document.SchemaVersion, document.SchemaVersion),
            Text(V.Document.Key, document.Key),
            Text(V.Document.Owner, document.Owner),
            Part(V.Document.Name, document.Name, Write),
            Part(V.Document.CaseTitle, document.CaseTitle, Write),
            Text(V.Document.Calendar, document.Calendar),
            Part(V.Document.Access, document.Access, Write),
            Map(V.Document.Variables, document.Variables, Write),
            List(V.Document.Queues, document.Queues, Write),
            Map(V.Document.ReasonLists, document.ReasonLists, reasons => Array(reasons, Write)),
            List(V.Document.Decisions, document.Decisions, Write),
            List(V.Document.Messages, document.Messages, Write),
            List(V.Document.Steps, document.Steps, Write),
            List(V.Document.Transitions, document.Transitions, Write),
            Part(V.Document.Layout, withLayout ? document.Layout : null, Write));

        private void Write(BilingualText text) => Object(
            V.Bilingual.Vocabulary,
            Text(V.Bilingual.En, text.En),
            Text(V.Bilingual.Ar, text.Ar));

        private void Write(DefinitionAccess access) => Object(
            V.Access.Vocabulary,
            Part(V.Access.Start, access.Start, Write),
            Part(V.Access.Read, access.Read, Write),
            Part(V.Access.Administer, access.Administer, Write),
            List(V.Access.Clients, access.Clients, Write));

        private void Write(VariableDeclaration variable) => Object(
            V.Variable.Vocabulary,
            Word(V.Variable.Type, variable.Type),
            Flag(V.Variable.Required, variable.Required),
            Number(V.Variable.Min, variable.Min),
            Number(V.Variable.Max, variable.Max),
            Integer(V.Variable.MaxLength, variable.MaxLength),
            List(V.Variable.Enum, variable.Enum, Write),
            Flag(V.Variable.Sensitive, variable.Sensitive));

        private void Write(QueueDeclaration queue) => Object(
            V.Queue.Vocabulary,
            Text(V.Queue.Code, queue.Code),
            Part(V.Queue.Name, queue.Name, Write),
            Part(V.Queue.Audience, queue.Audience, Write),
            Word(V.Queue.Distribution, queue.Distribution),
            Integer(V.Queue.CapacityPerPerson, queue.CapacityPerPerson),
            Part(V.Queue.ReturnAfterAbsence, queue.ReturnAfterAbsence, Write));

        private void Write(Reason reason) => Object(
            V.Reason.Vocabulary,
            Text(V.Reason.Code, reason.Code),
            Part(V.Reason.Name, reason.Name, Write));

        private void Write(DecisionTable decision) => Object(
            V.Decision.Vocabulary,
            Text(V.Decision.Code, decision.Code),
            Word(V.Decision.HitPolicy, decision.HitPolicy),
            List(V.Decision.Rules, decision.Rules, Write),
            Map(V.Decision.Default, decision.Default, Write));

        private void Write(DecisionRule rule) => Object(
            V.DecisionRule.Vocabulary,
            Part(V.DecisionRule.When, rule.When, Write),
            Map(V.DecisionRule.Then, rule.Then, Write));

        private void Write(MessageDeclaration message) => Object(
            V.Message.Vocabulary,
            Text(V.Message.Name, message.Name),
            Map(V.Message.Payload, message.Payload, Write),
            Word(V.Message.WhenNotAwaited, message.WhenNotAwaited),
            Part(V.Message.KeepFor, message.KeepFor, Write),
            Part(V.Message.Starts, message.Starts, Write));

        private void Write(MessageStarts starts) => Object(
            V.MessageStarts.Vocabulary,
            Map(V.MessageStarts.Variables, starts.Variables, Write));

        private void Write(Step step) => Object(
            V.Step.Vocabulary,
            Text(V.Step.Code, step.Code),
            Word(V.Step.Kind, step.Kind),
            Text(V.Step.Outcome, step.Outcome),
            Part(V.Step.Name, step.Name, Write),
            List(V.Step.OnEnter, step.OnEnter, Write),
            List(V.Step.OnExit, step.OnExit, Write),
            Part(V.Step.Task, step.Task, Write),
            Part(V.Step.Job, step.Job, Write),
            List(V.Step.Branches, step.Branches, Write),
            Part(V.Step.Join, step.Join, Write),
            List(V.Step.EndEarlyOn, step.EndEarlyOn, Write),
            Part(V.Step.Call, step.Call, Write));

        private void Write(TaskBlock task) => Object(
            V.Task.Vocabulary,
            Part(V.Task.Title, task.Title, Write),
            Text(V.Task.Queue, task.Queue),
            Part(V.Task.Actors, task.Actors, Write),
            Word(V.Task.Assignment, task.Assignment),
            Text(V.Task.RetainFrom, task.RetainFrom),
            Flag(V.Task.HolderOnly, task.HolderOnly),
            Part(V.Task.Multi, task.Multi, Write),
            Part(V.Task.Sla, task.Sla, Write),
            Word(V.Task.SlaFrom, task.SlaFrom),
            Flag(V.Task.BusinessTime, task.BusinessTime),
            List(V.Task.Escalation, task.Escalation, Write),
            Part(V.Task.Fallback, task.Fallback, Write));

        private void Write(MultiBlock multi) => Object(
            V.Multi.Vocabulary,
            Word(V.Multi.Mode, multi.Mode),
            Map(V.Multi.Completion, multi.Completion, Write));

        private void Write(CompletionRule rule)
        {
            if (rule.Kind == CompletionKind.Count)
            {
                Count(rule.Count);
            }
            else
            {
                writer.WriteStringValue(V.WordOf(rule.Kind));
            }
        }

        private void Write(Join join)
        {
            if (join.Kind == JoinKind.Count)
            {
                Count(join.Count);
            }
            else
            {
                writer.WriteStringValue(V.WordOf(join.Kind));
            }
        }

        private void Count(int? count) => Object(V.Forms.Count, Integer(V.Forms.CountKey, count ?? 0));

        private void Write(EscalationEntry entry) => Object(
            V.Escalation.Vocabulary,
            Part(V.Escalation.After, entry.After, Write),
            Word(V.Escalation.Action, entry.Action),
            Part(V.Escalation.To, entry.To, Write),
            Text(V.Escalation.Template, entry.Template),
            Text(V.Escalation.Transition, entry.Transition));

        private void Write(JobBlock job) => Object(
            V.Job.Vocabulary,
            Text(V.Job.Type, job.Type),
            Map(V.Job.Input, job.Input, Write),
            Text(V.Job.ResultInto, job.ResultInto),
            Integer(V.Job.Retries, job.Retries),
            Part(V.Job.Backoff, job.Backoff, Write),
            Part(V.Job.Timeout, job.Timeout, Write));

        private void Write(ForkBranch branch) => Object(
            V.Branch.Vocabulary,
            Text(V.Branch.Code, branch.Code),
            Text(V.Branch.Start, branch.Start),
            List(V.Branch.Outputs, branch.Outputs, Write));

        private void Write(CallBlock call) => Object(
            V.Call.Vocabulary,
            Text(V.Call.Definition, call.Definition),
            Part(V.Call.Version, call.Version, Write),
            Map(V.Call.Input, call.Input, Write),
            List(V.Call.Outputs, call.Outputs, Write));

        private void Write(CallVersion version)
        {
            if (version.Number is { } number)
            {
                writer.WriteNumberValue(number);
            }
            else
            {
                writer.WriteStringValue(V.Call.Latest);
            }
        }

        private void Write(Transition transition) => Object(
            V.Transition.Vocabulary,
            Text(V.Transition.Code, transition.Code),
            Text(V.Transition.From, transition.From),
            Text(V.Transition.To, transition.To),
            Word(V.Transition.Trigger, transition.Trigger),
            Integer(V.Transition.Order, transition.Order),
            Part(V.Transition.Name, transition.Name, Write),
            Word(V.Transition.On, transition.On),
            Part(V.Transition.Condition, transition.Condition, Write),
            Part(V.Transition.Rights, transition.Rights, Write),
            List(V.Transition.Form, transition.Form, Write),
            Flag(V.Transition.RequiresComment, transition.RequiresComment),
            Flag(V.Transition.RequiresReason, transition.RequiresReason),
            Text(V.Transition.ReasonList, transition.ReasonList),
            List(V.Transition.Effects, transition.Effects, Write),
            Part(V.Transition.Wait, transition.Wait, Write),
            Flag(V.Transition.BusinessTime, transition.BusinessTime),
            Text(V.Transition.Message, transition.Message),
            Text(V.Transition.ErrorCode, transition.ErrorCode));

        private void Write(TransitionRights rights) => Object(
            V.Rights.Vocabulary,
            Part(V.Rights.Allow, rights.Allow, Write),
            Flag(V.Rights.NotStarter, rights.NotStarter),
            List(V.Rights.NotActorOf, rights.NotActorOf, Write));

        private void Write(FormField field) => Object(
            V.FormField.Vocabulary,
            Text(V.FormField.Key, field.Key),
            Part(V.FormField.Label, field.Label, Write),
            Word(V.FormField.Type, field.Type),
            Flag(V.FormField.Required, field.Required),
            Number(V.FormField.Min, field.Min),
            Number(V.FormField.Max, field.Max),
            Integer(V.FormField.MaxLength, field.MaxLength),
            List(V.FormField.Options, field.Options, Write));

        private void Write(FormOption option) => Object(
            V.FormOption.Vocabulary,
            Part(V.FormOption.Value, option.Value, Write),
            Part(V.FormOption.Label, option.Label, Write));

        private void Write(ActorRule rule) => Object(
            V.Actor.Vocabulary,
            List(V.Actor.Users, rule.Users, Write),
            List(V.Actor.Groups, rule.Groups, group => writer.WriteStringValue(group.ToString())),
            Flag(V.Actor.Scoped, rule.Scoped),
            Text(V.Actor.Permission, rule.Permission),
            Part(V.Actor.ManagerOf, rule.ManagerOf, Write),
            Flag(V.Actor.Starter, rule.Starter),
            Flag(V.Actor.Holder, rule.Holder));

        private void Write(ActorUser user)
        {
            if (user is ReferenceUser reference)
            {
                Reference(reference.Path);
            }
            else
            {
                writer.WriteStringValue(((LiteralUser)user).Subject);
            }
        }

        private void Write(ManagerOf managerOf)
        {
            // The short form whenever it says everything: "starter" is { "of": "starter" }.
            if (managerOf is { Relation: null, Source: null, Of: StarterSubject or HolderSubject })
            {
                Write(managerOf.Of);
                return;
            }

            Object(
                V.ManagerOf.Vocabulary,
                Part(V.ManagerOf.Of, managerOf.Of, Write),
                Text(V.ManagerOf.Relation, managerOf.Relation),
                Text(V.ManagerOf.Source, managerOf.Source));
        }

        private void Write(ManagerOfSubject subject)
        {
            switch (subject)
            {
                case ReferenceSubject reference:
                    Reference(reference.Path);
                    break;
                case HolderSubject:
                    writer.WriteStringValue(V.ManagerOf.Holder);
                    break;
                default:
                    writer.WriteStringValue(V.ManagerOf.Starter);
                    break;
            }
        }

        private void Write(Condition condition)
        {
            switch (condition)
            {
                case AllCondition all:
                    Object(V.Condition.Vocabulary, List(V.Condition.All, all.Conditions, Write));
                    break;
                case AnyCondition any:
                    Object(V.Condition.Vocabulary, List(V.Condition.Any, any.Conditions, Write));
                    break;
                case NotCondition negation:
                    Object(V.Condition.Vocabulary, Part(V.Condition.Not, negation.Condition, Write));
                    break;
                case FieldCondition test:
                    Object(
                        V.Condition.Vocabulary,
                        Text(V.Condition.Field, test.Field?.ToString()),
                        Word(V.Condition.Op, test.Op),
                        Part(V.Condition.Value, test.Value, Write),
                        Text(V.Condition.ValueOf, test.ValueOf?.ToString()));
                    break;
            }
        }

        private void Write(Value value)
        {
            switch (value)
            {
                case ReferenceValue reference:
                    Reference(reference.Path);
                    break;
                case NowValue:
                    Object(V.Forms.Now, Flag(V.Forms.NowKey, true));
                    break;
                case LiteralValue literal:
                    Write(literal.Literal);
                    break;
            }
        }

        private void Write(DurationSpec duration)
        {
            switch (duration)
            {
                case LiteralDuration literal:
                    writer.WriteStringValue(literal.Period.ToString());
                    break;
                case SettingDuration setting:
                    Object(V.Forms.Setting, Text(V.Forms.SettingKey, setting.Key));
                    break;
                case ReferenceDuration reference:
                    Reference(reference.Path);
                    break;
            }
        }

        private void Write(Effect effect)
        {
            var kind = Word(V.Effect.Do, effect.Do);
            switch (effect)
            {
                case SetVariablesEffect set:
                    Object(V.Effect.Vocabulary, kind, Map(V.Effect.Set, set.Set, Write));
                    break;
                case IncrementEffect increment:
                    Object(V.Effect.Vocabulary, kind, Text(V.Effect.Variable, increment.Variable), Number(V.Effect.By, increment.By));
                    break;
                case DecideEffect decide:
                    Object(V.Effect.Vocabulary, kind, Text(V.Effect.Decision, decide.Decision), Text(V.Effect.Into, decide.Into));
                    break;
                case SetPriorityEffect priority:
                    Object(V.Effect.Vocabulary, kind, Part(V.Effect.Value, priority.Value, Write));
                    break;
                case RaiseSignalEffect signal:
                    Object(V.Effect.Vocabulary, kind, Text(V.Effect.Type, signal.Type), Map(V.Effect.Payload, signal.Payload, Write));
                    break;
                case NotifyEffect notify:
                    Object(V.Effect.Vocabulary, kind, Part(V.Effect.To, notify.To, Write), Text(V.Effect.Template, notify.Template));
                    break;
            }
        }

        private void Write(DataValue value) => value.WriteTo(writer, sortKeys: true);

        private void Write(string text) => writer.WriteStringValue(text);

        private void Reference(FieldPath path) => Object(V.Forms.Reference, Text(V.Forms.ReferenceKey, path?.ToString()));

        private void Array<T>(IEnumerable<T> items, Action<T> write)
        {
            writer.WriteStartArray();
            foreach (var item in items)
            {
                write(item);
            }

            writer.WriteEndArray();
        }

        /// <summary>Writes the members that have a value, in the sequence the vocabulary gives them.</summary>
        private void Object(ObjectVocabulary vocabulary, params Member[] members)
        {
            writer.WriteStartObject();
            foreach (var member in members.Where(member => member.Write is not null).OrderBy(member => Position(vocabulary, member.Name)))
            {
                writer.WritePropertyName(member.Name);
                member.Write!();
            }

            writer.WriteEndObject();
        }

        private static int Position(ObjectVocabulary vocabulary, string name)
        {
            var position = vocabulary.PositionOf(name);
            return position >= 0 ? position : throw new InvalidOperationException($"The vocabulary of {vocabulary.Name} has no property '{name}'.");
        }

        // A member of an object: its name and how its value is written; no writer when there is no value.

        private Member Text(string name, string? value) => new(name, value is null ? null : () => writer.WriteStringValue(value));

        private Member Flag(string name, bool? value) => new(name, value is { } flag ? () => writer.WriteBooleanValue(flag) : null);

        private Member Integer(string name, int? value) => new(name, value is { } number ? () => writer.WriteNumberValue(number) : null);

        private Member Number(string name, decimal? value) => new(name, value is { } number ? () => JsonText.WriteNumber(writer, number) : null);

        private Member Word<TEnum>(string name, TEnum value)
            where TEnum : struct, Enum => new(name, () => writer.WriteStringValue(V.WordOf(value)));

        private Member Word<TEnum>(string name, TEnum? value)
            where TEnum : struct, Enum => value is { } word ? Word(name, word) : new Member(name, null);

        private static Member Part<T>(string name, T? value, Action<T> write)
            where T : class => new(name, value is null ? null : () => write(value));

        private Member List<T>(string name, ValueList<T>? items, Action<T> write) => new(name, items is null ? null : () => Array(items, write));

        /// <summary>A map with free keys: its entries in ordinal key sequence.</summary>
        private Member Map<T>(string name, OrderedMap<T>? map, Action<T> write) => new(name, map is null ? null : () =>
        {
            writer.WriteStartObject();
            foreach (var entry in map.SortedByKey())
            {
                writer.WritePropertyName(entry.Key);
                write(entry.Value);
            }

            writer.WriteEndObject();
        });

        private readonly record struct Member(string Name, Action? Write);
    }
}
