using System.Diagnostics.CodeAnalysis;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions;

/// <summary>
/// The single place that knows the JSON spelling of a definition document (docs/plans/WORKFLOW-PLAN.md §§3.1–3.4): for every
/// object type its property names, in the canonical order the serializer writes them, and for every closed word list
/// its words. The parser and the serializer read nothing else, and the published schema is tested against it.
/// <code>
/// DefinitionVocabulary.Step.Kind                      // "kind"
/// DefinitionVocabulary.WordOf(StepKind.Task)          // "task"
/// DefinitionVocabulary.TryRead("roundRobin", out QueueDistribution distribution)
/// </code>
/// </summary>
public static class DefinitionVocabulary
{
    /// <summary>The property names of every object type, by the name of the object type.</summary>
    public static ValueList<ObjectVocabulary> Objects { get; } =
    [
        Document.Vocabulary, Bilingual.Vocabulary, Access.Vocabulary, Variable.Vocabulary, Queue.Vocabulary,
        Reason.Vocabulary, Decision.Vocabulary, DecisionRule.Vocabulary, Message.Vocabulary, MessageStarts.Vocabulary,
        Step.Vocabulary, Task.Vocabulary, Multi.Vocabulary, Escalation.Vocabulary, Job.Vocabulary, Branch.Vocabulary,
        Call.Vocabulary, Transition.Vocabulary, Rights.Vocabulary, FormField.Vocabulary, FormOption.Vocabulary,
        Actor.Vocabulary, ManagerOf.Vocabulary, Condition.Vocabulary, Effect.Vocabulary, Forms.Reference, Forms.Now,
        Forms.Setting, Forms.Count,
    ];

    /// <summary>The words of every closed word list, by the name of its enum type.</summary>
    public static ValueList<IEnumVocabulary> Enums { get; } =
    [
        Words<StepKind>(), Words<TransitionTrigger>(), Words<TransitionOn>(), Words<TaskAssignment>(), Words<SlaFrom>(),
        Words<MultiMode>(), Words<CompletionKind>(), Words<EscalationAction>(), Words<JoinKind>(),
        Words<QueueDistribution>(), Words<VariableType>(), Words<WhenNotAwaited>(), Words<FormFieldType>(),
        Words<HitPolicy>(), Words<ConditionOperator>(), Words<EffectKind>(), Words<FieldRoot>(),
    ];

    /// <summary>The words of <typeparamref name="TEnum"/>.</summary>
    public static EnumVocabulary<TEnum> Words<TEnum>()
        where TEnum : struct, Enum => EnumWords<TEnum>.Instance;

    /// <summary>The JSON word of <paramref name="value"/>: <c>shortestQueue</c> for <see cref="QueueDistribution.ShortestQueue"/>.</summary>
    public static string WordOf<TEnum>(TEnum value)
        where TEnum : struct, Enum => EnumWords<TEnum>.Instance.WordOf(value);

    /// <summary>The member of <typeparamref name="TEnum"/> written <paramref name="word"/>; false for an unknown word.</summary>
    public static bool TryRead<TEnum>([NotNullWhen(true)] string? word, out TEnum value)
        where TEnum : struct, Enum => EnumWords<TEnum>.Instance.TryRead(word, out value);

    /// <summary>The object vocabulary named <paramref name="name"/>, or null.</summary>
    public static ObjectVocabulary? Find(string name) => Objects.FirstOrDefault(vocabulary => vocabulary.Name == name);

    /// <summary>The definition document itself.</summary>
    public static class Document
    {
        public const string SchemaVersion = "schemaVersion";
        public const string Key = "key";
        public const string Owner = "owner";
        public const string Name = "name";
        public const string CaseTitle = "caseTitle";
        public const string Calendar = "calendar";
        public const string Access = "access";
        public const string Variables = "variables";
        public const string Queues = "queues";
        public const string ReasonLists = "reasonLists";
        public const string Decisions = "decisions";
        public const string Messages = "messages";
        public const string Steps = "steps";
        public const string Transitions = "transitions";
        public const string Layout = "layout";

        public static ObjectVocabulary Vocabulary { get; } = new(
            nameof(DefinitionDocument),
            [SchemaVersion, Key, Owner, Name, CaseTitle, Calendar, Access, Variables, Queues, ReasonLists, Decisions, Messages, Steps, Transitions, Layout]);
    }

    /// <summary>A name or a title in two languages.</summary>
    public static class Bilingual
    {
        public const string En = "en";
        public const string Ar = "ar";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(BilingualText), [En, Ar]);
    }

    /// <summary><c>access</c>.</summary>
    public static class Access
    {
        public const string Start = "start";
        public const string Read = "read";
        public const string Administer = "administer";
        public const string Clients = "clients";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(DefinitionAccess), [Start, Read, Administer, Clients]);
    }

    /// <summary>A variable declaration and a message payload field.</summary>
    public static class Variable
    {
        public const string Type = "type";
        public const string Required = "required";
        public const string Min = "min";
        public const string Max = "max";
        public const string MaxLength = "maxLength";
        public const string Enum = "enum";
        public const string Sensitive = "sensitive";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(VariableDeclaration), [Type, Required, Min, Max, MaxLength, Enum, Sensitive]);
    }

    /// <summary>A queue.</summary>
    public static class Queue
    {
        public const string Code = "code";
        public const string Name = "name";
        public const string Audience = "audience";
        public const string Distribution = "distribution";
        public const string CapacityPerPerson = "capacityPerPerson";
        public const string ReturnAfterAbsence = "returnAfterAbsence";

        public static ObjectVocabulary Vocabulary { get; } = new(
            nameof(QueueDeclaration), [Code, Name, Audience, Distribution, CapacityPerPerson, ReturnAfterAbsence]);
    }

    /// <summary>An entry of a reason list.</summary>
    public static class Reason
    {
        public const string Code = "code";
        public const string Name = "name";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Model.Reason), [Code, Name]);
    }

    /// <summary>A decision table.</summary>
    public static class Decision
    {
        public const string Code = "code";
        public const string HitPolicy = "hitPolicy";
        public const string Rules = "rules";
        public const string Default = "default";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(DecisionTable), [Code, HitPolicy, Rules, Default]);
    }

    /// <summary>A rule of a decision table.</summary>
    public static class DecisionRule
    {
        public const string When = "when";
        public const string Then = "then";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Rules.DecisionRule), [When, Then]);
    }

    /// <summary>A message declaration.</summary>
    public static class Message
    {
        public const string Name = "name";
        public const string Payload = "payload";
        public const string WhenNotAwaited = "whenNotAwaited";
        public const string KeepFor = "keepFor";
        public const string Starts = "starts";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(MessageDeclaration), [Name, Payload, WhenNotAwaited, KeepFor, Starts]);
    }

    /// <summary><c>starts</c> of a message.</summary>
    public static class MessageStarts
    {
        public const string Variables = "variables";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Model.MessageStarts), [Variables]);
    }

    /// <summary>A step. <see cref="Of"/> says which of its properties belong to which kind.</summary>
    public static class Step
    {
        public const string Code = "code";
        public const string Kind = "kind";
        public const string Name = "name";
        public const string OnEnter = "onEnter";
        public const string OnExit = "onExit";
        public const string Task = "task";
        public const string Job = "job";
        public const string Branches = "branches";
        public const string Join = "join";
        public const string EndEarlyOn = "endEarlyOn";
        public const string Call = "call";
        public const string Outcome = "outcome";

        /// <summary>The sequence of the plan's examples: an end step writes its <c>outcome</c> before its <c>name</c>.</summary>
        public static ObjectVocabulary Vocabulary { get; } = new(
            nameof(Model.Step), [Code, Kind, Outcome, Name, OnEnter, OnExit, Task, Job, Branches, Join, EndEarlyOn, Call]);

        /// <summary>The properties every step may carry, whatever its kind.</summary>
        public static ValueList<string> Common { get; } = [Code, Kind, Name, OnEnter, OnExit];

        /// <summary>The words a <c>join</c> is written with as a text; its fourth form is <see cref="Forms.Count"/>.</summary>
        public static ValueList<string> JoinWords { get; } = [WordOf(JoinKind.All), WordOf(JoinKind.Any), WordOf(JoinKind.None)];

        /// <summary>The properties a step of <paramref name="kind"/> carries beyond <see cref="Common"/>.</summary>
        public static VariantVocabulary Of(StepKind kind) => kind switch
        {
            StepKind.Task => TaskKind,
            StepKind.Job => JobKind,
            StepKind.Fork => ForkKind,
            StepKind.Call => CallKind,
            StepKind.End => EndKind,
            _ => VariantVocabulary.None,
        };

        private static VariantVocabulary TaskKind { get; } = new([Task], []);

        private static VariantVocabulary JobKind { get; } = new([Job], []);

        private static VariantVocabulary ForkKind { get; } = new([Branches, Join], [EndEarlyOn]);

        private static VariantVocabulary CallKind { get; } = new([Call], []);

        private static VariantVocabulary EndKind { get; } = new([Outcome], []);
    }

    /// <summary>The <c>task</c> object of a task step.</summary>
    public static class Task
    {
        public const string Title = "title";
        public const string Queue = "queue";
        public const string Actors = "actors";
        public const string Assignment = "assignment";
        public const string RetainFrom = "retainFrom";
        public const string HolderOnly = "holderOnly";
        public const string Multi = "multi";
        public const string Sla = "sla";
        public const string SlaFrom = "slaFrom";
        public const string BusinessTime = "businessTime";
        public const string Escalation = "escalation";
        public const string Fallback = "fallback";

        public static ObjectVocabulary Vocabulary { get; } = new(
            nameof(TaskBlock),
            [Title, Queue, Actors, Assignment, RetainFrom, HolderOnly, Multi, Sla, SlaFrom, BusinessTime, Escalation, Fallback]);
    }

    /// <summary><c>multi</c> of a task. A completion rule is the word <c>any</c> or <c>all</c>, or <see cref="Forms.Count"/>.</summary>
    public static class Multi
    {
        public const string Mode = "mode";
        public const string Completion = "completion";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(MultiBlock), [Mode, Completion]);

        /// <summary>The words a completion rule is written with as a text; its third form is <see cref="Forms.Count"/>.</summary>
        public static ValueList<string> CompletionWords { get; } = [WordOf(CompletionKind.Any), WordOf(CompletionKind.All)];
    }

    /// <summary>An escalation entry. <see cref="Of"/> says which of its properties belong to which action.</summary>
    public static class Escalation
    {
        public const string After = "after";
        public const string Action = "action";
        public const string To = "to";
        public const string Template = "template";
        public const string Transition = "transition";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(EscalationEntry), [After, Action, To, Template, Transition]);

        /// <summary>The properties every entry carries, whatever its action.</summary>
        public static ValueList<string> Common { get; } = [After, Action];

        /// <summary>The properties an entry of <paramref name="action"/> carries beyond <see cref="Common"/>.</summary>
        public static VariantVocabulary Of(EscalationAction action) => action switch
        {
            EscalationAction.Notify => NotifyAction,
            EscalationAction.Reassign => ReassignAction,
            EscalationAction.Move => MoveAction,
            _ => VariantVocabulary.None,
        };

        private static VariantVocabulary NotifyAction { get; } = new([To, Template], []);

        private static VariantVocabulary ReassignAction { get; } = new([To], []);

        private static VariantVocabulary MoveAction { get; } = new([Transition], []);
    }

    /// <summary>The <c>job</c> object of a job step.</summary>
    public static class Job
    {
        public const string Type = "type";
        public const string Input = "input";
        public const string ResultInto = "resultInto";
        public const string Retries = "retries";
        public const string Backoff = "backoff";
        public const string Timeout = "timeout";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(JobBlock), [Type, Input, ResultInto, Retries, Backoff, Timeout]);
    }

    /// <summary>A branch of a fork. A join is one of the words of <see cref="JoinKind"/>, or <see cref="Forms.Count"/>.</summary>
    public static class Branch
    {
        public const string Code = "code";
        public const string Start = "start";
        public const string Outputs = "outputs";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(ForkBranch), [Code, Start, Outputs]);
    }

    /// <summary>The <c>call</c> object of a call step. A version is <see cref="Latest"/> or a number.</summary>
    public static class Call
    {
        public const string Definition = "definition";
        public const string Version = "version";
        public const string Input = "input";
        public const string Outputs = "outputs";

        /// <summary>The word of <see cref="CallVersion.Latest"/>.</summary>
        public const string Latest = "latest";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(CallBlock), [Definition, Version, Input, Outputs]);
    }

    /// <summary>A transition. <see cref="OnlyOn"/> says which of its properties the parser ties to one trigger.</summary>
    public static class Transition
    {
        public const string Code = "code";
        public const string From = "from";
        public const string To = "to";
        public const string Trigger = "trigger";
        public const string Order = "order";
        public const string Name = "name";
        public const string On = "on";
        public const string Condition = "condition";
        public const string Rights = "rights";
        public const string Form = "form";
        public const string RequiresComment = "requiresComment";
        public const string RequiresReason = "requiresReason";
        public const string ReasonList = "reasonList";
        public const string Effects = "effects";
        public const string Wait = "wait";
        public const string BusinessTime = "businessTime";
        public const string Message = "message";
        public const string ErrorCode = "errorCode";

        public static ObjectVocabulary Vocabulary { get; } = new(
            nameof(Model.Transition),
            [Code, From, To, Trigger, Order, Name, On, Condition, Rights, Form, RequiresComment, RequiresReason, ReasonList, Effects, Wait, BusinessTime, Message, ErrorCode]);

        /// <summary>
        /// The properties the parser accepts on one trigger only: <c>wait</c> and <c>businessTime</c> on <c>timer</c>,
        /// <c>message</c> on <c>message</c>, <c>errorCode</c> on <c>jobFailed</c>. (The six properties of a manual
        /// transition are not here: WF008 judges them.)
        /// </summary>
        public static ValueList<KeyValuePair<string, TransitionTrigger>> OnlyOn { get; } =
        [
            new(Wait, TransitionTrigger.Timer),
            new(BusinessTime, TransitionTrigger.Timer),
            new(Message, TransitionTrigger.Message),
            new(ErrorCode, TransitionTrigger.JobFailed),
        ];
    }

    /// <summary><c>rights</c> of a transition.</summary>
    public static class Rights
    {
        public const string Allow = "allow";
        public const string NotStarter = "notStarter";
        public const string NotActorOf = "notActorOf";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(TransitionRights), [Allow, NotStarter, NotActorOf]);
    }

    /// <summary>A field of a form.</summary>
    public static class FormField
    {
        public const string Key = "key";
        public const string Label = "label";
        public const string Type = "type";
        public const string Required = "required";
        public const string Min = "min";
        public const string Max = "max";
        public const string MaxLength = "maxLength";
        public const string Options = "options";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Model.FormField), [Key, Label, Type, Required, Min, Max, MaxLength, Options]);
    }

    /// <summary>A choice of a form field.</summary>
    public static class FormOption
    {
        public const string Value = "value";
        public const string Label = "label";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Model.FormOption), [Value, Label]);
    }

    /// <summary>An actor rule. An entry of <c>users</c> is a user id or <see cref="Forms.Reference"/>; a group is <c>CODE</c> or <c>source:CODE</c>.</summary>
    public static class Actor
    {
        public const string Users = "users";
        public const string Groups = "groups";
        public const string Scoped = "scoped";
        public const string Permission = "permission";
        public const string ManagerOf = "managerOf";
        public const string Starter = "starter";
        public const string Holder = "holder";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(ActorRule), [Users, Groups, Scoped, Permission, ManagerOf, Starter, Holder]);
    }

    /// <summary>
    /// The long form of <c>managerOf</c>. Its <c>of</c>, and the short form of <c>managerOf</c> itself, is the word
    /// <see cref="Starter"/> or <see cref="Holder"/>; <c>of</c> may also be <see cref="Forms.Reference"/>.
    /// </summary>
    public static class ManagerOf
    {
        public const string Of = "of";
        public const string Relation = "relation";
        public const string Source = "source";

        /// <summary>The word for the person who started the root case.</summary>
        public const string Starter = "starter";

        /// <summary>The word for the holder of the entry's task.</summary>
        public const string Holder = "holder";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Rules.ManagerOf), [Of, Relation, Source]);

        /// <summary>The words of a subject; its third form is <see cref="Forms.Reference"/>.</summary>
        public static ValueList<string> SubjectWords { get; } = [Starter, Holder];
    }

    /// <summary>A condition: one of <c>all</c>, <c>any</c>, <c>not</c>, or a field test.</summary>
    public static class Condition
    {
        public const string All = "all";
        public const string Any = "any";
        public const string Not = "not";
        public const string Field = "field";
        public const string Op = "op";
        public const string Value = "value";
        public const string ValueOf = "valueOf";

        public static ObjectVocabulary Vocabulary { get; } = new(nameof(Rules.Condition), [All, Any, Not, Field, Op, Value, ValueOf]);
    }

    /// <summary>An effect. <see cref="Of"/> says which parameters belong to which <c>do</c>.</summary>
    public static class Effect
    {
        public const string Do = "do";
        public const string Set = "set";
        public const string Variable = "variable";
        public const string By = "by";
        public const string Decision = "decision";
        public const string Into = "into";
        public const string Value = "value";
        public const string Type = "type";
        public const string Payload = "payload";
        public const string To = "to";
        public const string Template = "template";

        public static ObjectVocabulary Vocabulary { get; } = new(
            nameof(Rules.Effect), [Do, Set, Variable, By, Decision, Into, Value, Type, Payload, To, Template]);

        /// <summary>The parameters of the effect <paramref name="kind"/>, beside <c>do</c>.</summary>
        public static VariantVocabulary Of(EffectKind kind) => kind switch
        {
            EffectKind.SetVariables => SetVariablesParameters,
            EffectKind.Increment => IncrementParameters,
            EffectKind.Decide => DecideParameters,
            EffectKind.SetPriority => SetPriorityParameters,
            EffectKind.RaiseSignal => RaiseSignalParameters,
            EffectKind.Notify => NotifyParameters,
            _ => VariantVocabulary.None,
        };

        private static VariantVocabulary SetVariablesParameters { get; } = new([Set], []);

        private static VariantVocabulary IncrementParameters { get; } = new([Variable], [By]);

        private static VariantVocabulary DecideParameters { get; } = new([Decision, Into], []);

        private static VariantVocabulary SetPriorityParameters { get; } = new([Value], []);

        private static VariantVocabulary RaiseSignalParameters { get; } = new([Type, Payload], []);

        private static VariantVocabulary NotifyParameters { get; } = new([To, Template], []);
    }

    /// <summary>The small objects that stand where a plain value could: each has exactly one property.</summary>
    public static class Forms
    {
        /// <summary><c>{ "$": "&lt;field&gt;" }</c>: a value, a duration, a user or the subject of <c>managerOf</c> read from a field.</summary>
        public const string ReferenceKey = "$";

        /// <summary><c>{ "$now": true }</c>: the time of the trigger, as a value.</summary>
        public const string NowKey = "$now";

        /// <summary><c>{ "setting": "key" }</c>: a duration read from a setting.</summary>
        public const string SettingKey = "setting";

        /// <summary><c>{ "count": n }</c>: a join or a completion rule by number.</summary>
        public const string CountKey = "count";

        /// <summary>A key of a literal map never starts with this: such a key is reserved for the forms above.</summary>
        public const string ReservedPrefix = "$";

        public static ObjectVocabulary Reference { get; } = new(nameof(Reference), [ReferenceKey]);

        public static ObjectVocabulary Now { get; } = new(nameof(Now), [NowKey]);

        public static ObjectVocabulary Setting { get; } = new(nameof(Setting), [SettingKey]);

        public static ObjectVocabulary Count { get; } = new(nameof(Count), [CountKey]);
    }

    /// <summary>The fixed words of field references (§3.3): the fields of the roots that have a closed list.</summary>
    public static class Fields
    {
        /// <summary><c>case.*</c>.</summary>
        public static ValueList<string> Case { get; } = ["id", "businessKey", "scope", "priority", "starter", "startedAt"];

        /// <summary><c>actor.*</c>.</summary>
        public static ValueList<string> Actor { get; } = ["id", "kind", "onBehalfOf", "groups"];

        /// <summary><c>step.enteredAt</c>.</summary>
        public const string StepEnteredAt = "enteredAt";

        /// <summary><c>step.votes.&lt;TRANSITION&gt;</c>.</summary>
        public const string StepVotes = "votes";

        /// <summary><c>job.result.*</c>.</summary>
        public const string JobResult = "result";

        /// <summary><c>job.errorCode</c>.</summary>
        public const string JobErrorCode = "errorCode";

        /// <summary><c>branches.&lt;CODE&gt;.outcome</c> and <c>calls.&lt;STEP&gt;.outcome</c>: the one name no output may take.</summary>
        public const string Outcome = "outcome";

        /// <summary><c>case.businessKey</c>: the one field of <c>case</c> a title may name.</summary>
        public const string CaseBusinessKey = "businessKey";
    }

    private static class EnumWords<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly EnumVocabulary<TEnum> Instance = new();
    }
}
