using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workflow.ArchitectureTests;

/// <summary>
/// The wire contract of the service, checked by reflection over the compiled Workflow.Contracts
/// (docs/WORKFLOW-PLAN.md §6.2 and §6.3). Other systems build against these records and after release the contract
/// may only grow, so the tables of the plan are written here once more: a record that is renamed, a field that is
/// dropped, moved or made optional, and a type that does not belong on the wire each fail a test.
/// A field is written as the plan writes it: its name, and "?" when it is optional.
/// </summary>
public class ContractRulesTests
{
    private const string ContractsNamespace = "Workflow.Contracts";
    private const string EventsNamespace = ContractsNamespace + ".Events";
    private const string CommandsNamespace = ContractsNamespace + ".Commands";

    /// <summary>What every case, task and job event starts with (§6.2).</summary>
    private const string CommonFields =
        "CaseId, RootCaseId, ParentCaseId?, BranchCode?, DefinitionKey, DefinitionVersion, BusinessKey?, CommandKey, CaseSeq, OccurredAtUtc";

    /// <summary>What every command starts with (§6.3).</summary>
    private const string CommandFields = "CommandId, Client, CommandKey";

    private static readonly Type[] CommonFieldTypes =
    [
        typeof(Guid), typeof(Guid), typeof(Guid?), typeof(string), typeof(string), typeof(int), typeof(string),
        typeof(string), typeof(long), typeof(DateTime),
    ];

    private static readonly Type[] CommandFieldTypes = [typeof(Guid), typeof(string), typeof(string)];

    /// <summary>The case, task and job events of §6.2, each with the fields of its own row.</summary>
    private static readonly Dictionary<string, string> CaseTreeEvents = new()
    {
        ["CaseStarted"] = "Scope, Step, StartedBy?, Client?",
        ["ChildCaseStarted"] = "Scope, Step, StartedBy?, Client?",
        ["CaseCompleted"] = "Outcome",
        ["ChildCaseCompleted"] = "Outcome",
        ["CaseCancelled"] = "Reason",
        ["ChildCaseCancelled"] = "Reason",
        ["CaseStepChanged"] = "FromStep, ToStep, Transition?, Trigger",
        ["CaseSuspended"] = "Reason",
        ["CaseResumed"] = "",
        ["CaseVersionChanged"] = "FromVersion, ToVersion, PlanId",
        ["CaseIncidentRaised"] = "IncidentId, Kind, Cause?",
        ["CaseIncidentResolved"] = "IncidentId, Resolution",
        ["CaseSignalRaised"] = "Type, PayloadJson",
        ["TaskCreated"] = "TaskId, Step, QueueCode?, DueAtUtc?",
        ["TaskAssigned"] = "TaskId, Assignee, OnBehalfOf?, Cause",
        ["TaskReleased"] = "TaskId, PreviousAssignee, Cause",
        ["TaskCompleted"] = "TaskId, Outcome, CompletedBy, OnBehalfOf?",
        ["TaskCancelled"] = "TaskId",
        ["TaskOverdue"] = "TaskId, DueAtUtc",
        ["TaskEscalated"] = "TaskId, Entry, Action",
        ["TaskNotificationRequested"] = "TaskId?, Template, Recipients",
        ["JobCreated"] = "JobId, JobType, Attempt, InputJson, DeadlineUtc",
        ["JobCancelled"] = "JobId",
    };

    /// <summary>The events that are about no case, each with its whole field list: no case fields and no CaseSeq (§6.2).</summary>
    private static readonly Dictionary<string, string> OtherEvents = new()
    {
        ["DefinitionPublished"] = "DefinitionId, DefinitionKey, Scope, Version, OccurredAtUtc",
        ["DefinitionRetired"] = "DefinitionId, DefinitionKey, Scope, Version, OccurredAtUtc",
        ["CommandRejected"] = "CommandId, CommandType, CommandKey, Client, Codes, OccurredAtUtc",
    };

    /// <summary>
    /// The commands of §6.3, each with the fields of its own row. Where the plan writes "CaseId? or DefinitionKey +
    /// BusinessKey + Scope?", the four are optional: a command names its case one way and leaves the other empty.
    /// </summary>
    private static readonly Dictionary<string, string> Commands = new()
    {
        ["StartCase"] = "DefinitionKey, BusinessKey, Scope?, Version?, VariablesJson, ActingUserId?",
        ["DeliverMessage"] = "MessageId, Name, CaseId?, DefinitionKey?, BusinessKey?, Scope?, PayloadJson, ActingUserId?",
        ["CompleteJob"] = "JobId, Attempt, ResultJson",
        ["FailJob"] = "JobId, Attempt, ErrorCode, Message?, Retry",
        ["CancelCase"] = "CaseId?, DefinitionKey?, BusinessKey?, Scope?, Reason, ActingUserId?",
        ["UpdateCaseVariables"] = "CaseId?, DefinitionKey?, BusinessKey?, Scope?, VariablesJson, ActingUserId?",
        ["UpsertPerson"] = "Subject, DisplayName?, Groups, Managers",
    };

    /// <summary>The small records the lists of an event carry.</summary>
    private static readonly Dictionary<string, string> EventParts = new()
    {
        ["NotificationRecipient"] = "Subject",
    };

    /// <summary>The small records the lists of a command carry.</summary>
    private static readonly Dictionary<string, string> CommandParts = new()
    {
        ["PersonGroup"] = "Code, Scope",
        ["PersonManager"] = "Relation, Subject",
    };

    /// <summary>What crosses Kafka as free-form data: a JSON string, in these properties and no other (§6.2, rule 2).</summary>
    private static readonly string[] JsonStrings =
    [
        "StartCase.VariablesJson", "UpdateCaseVariables.VariablesJson", "DeliverMessage.PayloadJson",
        "CompleteJob.ResultJson", "JobCreated.InputJson", "CaseSignalRaised.PayloadJson",
    ];

    /// <summary>The values that are an enum inside the engine and a string on the wire.</summary>
    private static readonly string[] EnumLikeValues =
    [
        "CaseStepChanged.Trigger", "CaseIncidentRaised.Kind", "CaseIncidentRaised.Cause", "CaseIncidentResolved.Resolution",
        "TaskAssigned.Cause", "TaskReleased.Cause", "TaskEscalated.Action",
    ];

    private static readonly string[] Helpers =
    [
        ContractsNamespace + ".WorkflowTopics", ContractsNamespace + ".WorkflowKeys", CommandsNamespace + ".WorkflowCommands",
    ];

    /// <summary>What a property is made of: the scalars JSON carries, a list, or another record of the contract.</summary>
    private static readonly Type[] Scalars =
    [
        typeof(string), typeof(bool), typeof(int), typeof(long), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset),
    ];

    private static readonly Assembly Contracts = WorkflowProjects.Load(WorkflowProjects.Contracts);

    /// <summary>Every record of the plan: its full name and its whole field list.</summary>
    private static readonly Dictionary<string, string> Planned = new(
    [
        .. CaseTreeEvents.Select(row => KeyValuePair.Create($"{EventsNamespace}.{row.Key}", Join(CommonFields, row.Value))),
        .. OtherEvents.Select(row => KeyValuePair.Create($"{EventsNamespace}.{row.Key}", row.Value)),
        .. EventParts.Select(row => KeyValuePair.Create($"{EventsNamespace}.{row.Key}", row.Value)),
        .. Commands.Select(row => KeyValuePair.Create($"{CommandsNamespace}.{row.Key}", Join(CommandFields, row.Value))),
        .. CommandParts.Select(row => KeyValuePair.Create($"{CommandsNamespace}.{row.Key}", row.Value)),
    ]);

    public static TheoryData<string> Records => [.. Planned.Keys];

    public static TheoryData<string> CaseTreeEventNames => [.. CaseTreeEvents.Keys.Select(name => $"{EventsNamespace}.{name}")];

    public static TheoryData<string> CommandNames => [.. Commands.Keys.Select(name => $"{CommandsNamespace}.{name}")];

    [Fact]
    public void Every_event_and_command_of_the_plan_is_public_and_nothing_else_is() =>
        Assert.Equal(
            Planned.Keys.Concat(Helpers).Order(StringComparer.Ordinal),
            Contracts.GetExportedTypes().Select(type => type.FullName!).Order(StringComparer.Ordinal));

    /// <summary>
    /// The plan names an eighth command, SetAvailability. The directory holds no availability yet and the service
    /// applies no such command, so the contracts do not carry it: seven are published.
    /// </summary>
    [Fact]
    public void The_contracts_have_23_case_task_and_job_events_3_other_events_and_the_7_commands_the_service_applies()
    {
        Assert.Equal(23, CaseTreeEvents.Count);
        Assert.Equal(3, OtherEvents.Count);
        Assert.Equal(7, Commands.Count);
    }

    /// <summary>
    /// The fields of a record are the parameters of its one constructor: their names, their sequence, and which of them
    /// are optional. No property stands beside them, so nothing reaches the wire that the plan does not name.
    /// </summary>
    [Theory]
    [MemberData(nameof(Records))]
    public void Every_record_has_exactly_the_fields_of_the_plan(string record)
    {
        var type = Named(record);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => property.Name);

        Assert.Equal(Split(Planned[record]), Fields(type).Select(Written));
        Assert.Equal(Fields(type).Select(field => field.Name!).Order(StringComparer.Ordinal), properties.Order(StringComparer.Ordinal));
        Assert.Empty(type.GetFields(BindingFlags.Public | BindingFlags.Instance));
    }

    [Theory]
    [MemberData(nameof(CaseTreeEventNames))]
    public void Every_case_task_and_job_event_has_the_common_fields(string record)
    {
        var first = Fields(Named(record)).Take(CommonFieldTypes.Length).ToArray();

        Assert.Equal(Split(CommonFields), first.Select(Written));
        Assert.Equal(CommonFieldTypes, first.Select(field => field.ParameterType));
    }

    [Theory]
    [MemberData(nameof(CommandNames))]
    public void Every_command_has_CommandId_Client_and_CommandKey(string record)
    {
        var first = Fields(Named(record)).Take(CommandFieldTypes.Length).ToArray();

        Assert.Equal(Split(CommandFields), first.Select(Written));
        Assert.Equal(CommandFieldTypes, first.Select(field => field.ParameterType));
    }

    /// <summary>
    /// §6.2, rule 2: no Dictionary, JsonElement, JsonNode, JsonObject or object — nor one of their relatives, nor an
    /// enum — in a property, in what a list or a nullable holds, or in a record a property leads to.
    /// </summary>
    [Theory]
    [MemberData(nameof(Records))]
    public void No_property_has_a_forbidden_type_anywhere_down_the_graph(string record) =>
        Assert.Empty(Reach(Named(record)).Where(reached => IsForbidden(reached.Type)).Select(Described));

    /// <summary>The same graph, read the other way: a closed set of types, so that a new kind of value is a decision.</summary>
    [Theory]
    [MemberData(nameof(Records))]
    public void Every_property_is_a_scalar_a_list_or_a_record_of_the_contract_all_the_way_down(string record) =>
        Assert.Empty(Reach(Named(record)).Where(reached => !IsWireType(reached.Type)).Select(Described));

    /// <summary>The two rules above have teeth: the walk enters a list and the record it holds, and the test knows its types.</summary>
    [Fact]
    public void The_graph_walk_reaches_into_lists_and_records_and_knows_the_forbidden_types()
    {
        var reached = Reach(Named($"{EventsNamespace}.TaskNotificationRequested"));

        Assert.Contains(("TaskNotificationRequested.TaskId<>", typeof(Guid)), reached);
        Assert.Contains(("TaskNotificationRequested.Recipients<>.Subject", typeof(Guid)), reached);
        Assert.All(
            [
                typeof(object), typeof(Dictionary<string, string>), typeof(IDictionary<string, int>),
                typeof(IReadOnlyDictionary<string, string>), typeof(System.Collections.Hashtable), typeof(JsonElement),
                typeof(JsonDocument), typeof(JsonNode), typeof(JsonObject), typeof(JsonArray), typeof(DayOfWeek),
            ],
            type => Assert.True(IsForbidden(type), type.Name));
        Assert.All(
            [typeof(object), typeof(decimal), typeof(List<string>), typeof(string[]), typeof(DayOfWeek), typeof(Uri)],
            type => Assert.False(IsWireType(type), type.Name));
        Assert.All(
            Scalars.Append(typeof(Guid?)).Append(typeof(IReadOnlyList<string>)),
            type => Assert.True(IsWireType(type) && !IsForbidden(type), type.Name));
    }

    [Theory]
    [MemberData(nameof(Records))]
    public void Every_record_is_sealed(string record) => Assert.True(IsSealedRecord(Named(record)), record);

    [Fact]
    public void Free_form_data_is_a_JSON_string_property()
    {
        var found = Planned.Keys.Select(Named)
            .SelectMany(type => type.GetProperties().Select(property => (Name: $"{type.Name}.{property.Name}", property.PropertyType)))
            .Where(property => property.Name.EndsWith("Json", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(JsonStrings.Order(StringComparer.Ordinal), found.Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.All(found, property => Assert.Equal(typeof(string), property.PropertyType));
    }

    [Fact]
    public void Enum_like_values_are_strings() =>
        Assert.All(EnumLikeValues, name =>
        {
            var parts = name.Split('.');
            var property = Named($"{EventsNamespace}.{parts[0]}").GetProperty(parts[1]);

            Assert.NotNull(property);
            Assert.Equal(typeof(string), property.PropertyType);
        });

    /// <summary>Topics, keys and factories are static classes that keep nothing: a key and a command depend on their arguments only.</summary>
    [Fact]
    public void The_helpers_are_static_and_hold_no_state() =>
        Assert.All(Helpers, name =>
        {
            var type = Named(name);

            Assert.True(type is { IsAbstract: true, IsSealed: true }, name);
            Assert.DoesNotContain(
                type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance),
                field => !field.IsLiteral);
        });

    private static Type Named(string fullName) =>
        Contracts.GetType(fullName) ?? throw new InvalidOperationException($"{fullName} is not in {WorkflowProjects.Contracts}.");

    private static ParameterInfo[] Fields(Type record) => Assert.Single(record.GetConstructors()).GetParameters();

    /// <summary>A field as the plan writes it: "Name", or "Name?" when it may be null.</summary>
    private static string Written(ParameterInfo field) => field.Name + (IsOptional(field) ? "?" : "");

    private static bool IsOptional(ParameterInfo field) =>
        field.ParameterType.IsValueType
            ? Nullable.GetUnderlyingType(field.ParameterType) is not null
            : new NullabilityInfoContext().Create(field).ReadState == NullabilityState.Nullable;

    private static string[] Split(string fields) => fields.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private static string Join(string first, string own) => own.Length == 0 ? first : $"{first}, {own}";

    private static bool IsSealedRecord(Type type) =>
        type is { IsClass: true, IsSealed: true, IsAbstract: false } && type.GetMethod("<Clone>$") is not null;

    private static bool IsForbidden(Type type) =>
        type == typeof(object)
        || type.IsEnum
        || type == typeof(JsonElement)
        || type == typeof(JsonDocument)
        || typeof(JsonNode).IsAssignableFrom(type)
        || typeof(System.Collections.IDictionary).IsAssignableFrom(type)
        || type.GetInterfaces().Append(type)
            .Where(shape => shape.IsGenericType)
            .Select(shape => shape.GetGenericTypeDefinition())
            .Any(shape => shape == typeof(IDictionary<,>) || shape == typeof(IReadOnlyDictionary<,>));

    private static bool IsWireType(Type type) =>
        Scalars.Contains(type)
        || (Nullable.GetUnderlyingType(type) is { } value && Scalars.Contains(value))
        || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        || (type.Assembly == Contracts && IsSealedRecord(type));

    private static string Described((string Path, Type Type) reached) => $"{reached.Path}: {reached.Type}";

    /// <summary>
    /// Every type a value of the record can hold: the type of each property, what an array, a nullable or another
    /// generic type is made of, and the same for every type of the contract on the way down.
    /// </summary>
    private static List<(string Path, Type Type)> Reach(Type record)
    {
        var reached = new List<(string Path, Type Type)>();
        ReachProperties(record, record.Name, [], reached);
        return reached;
    }

    private static void ReachProperties(Type owner, string path, HashSet<Type> entered, List<(string Path, Type Type)> reached)
    {
        if (!entered.Add(owner))
        {
            return;
        }

        foreach (var property in owner.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            ReachType(property.PropertyType, $"{path}.{property.Name}", entered, reached);
        }
    }

    private static void ReachType(Type type, string path, HashSet<Type> entered, List<(string Path, Type Type)> reached)
    {
        reached.Add((path, type));

        if (type.GetElementType() is { } element)
        {
            ReachType(element, path + "[]", entered, reached);
        }

        foreach (var argument in type.GetGenericArguments())
        {
            ReachType(argument, path + "<>", entered, reached);
        }

        if (type.Assembly == Contracts)
        {
            ReachProperties(type, path, entered, reached);
        }
    }
}
