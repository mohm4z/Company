using System.Reflection;
using System.Text.Json;
using Workflow.Contracts;
using Workflow.Contracts.Commands;
using Workflow.Contracts.Events;

namespace Workflow.Application.Tests.Contracts;

/// <summary>
/// What the contract tests share: the records of Workflow.Contracts under the topic the plan gives each of them
/// (docs/plans/WORKFLOW-PLAN.md §6.2 and §6.3), the serializer options of the platform's wire, and the place of the samples
/// in the source tree.
/// </summary>
internal static class ContractCatalog
{
    /// <summary>
    /// What the platform's outbox writes a record with and its consumers read it with: <c>MessageHeaders.JsonOptions</c>
    /// of BB.Messaging. This project cannot reference that library, so the same options are built here and
    /// <see cref="ContractWireTests"/> holds them against its source.
    /// </summary>
    public static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>The topic table of §6.2 and the command table of §6.3.</summary>
    public static readonly IReadOnlyDictionary<string, Type[]> Topics = new Dictionary<string, Type[]>
    {
        [WorkflowTopics.Cases] =
        [
            typeof(CaseStarted), typeof(CaseCompleted), typeof(CaseCancelled),
            typeof(ChildCaseStarted), typeof(ChildCaseCompleted), typeof(ChildCaseCancelled),
            typeof(CaseStepChanged), typeof(CaseSuspended), typeof(CaseResumed), typeof(CaseVersionChanged),
            typeof(CaseIncidentRaised), typeof(CaseIncidentResolved), typeof(CaseSignalRaised),
            typeof(CommandRejected),
        ],
        [WorkflowTopics.Tasks] =
        [
            typeof(TaskCreated), typeof(TaskAssigned), typeof(TaskReleased), typeof(TaskCompleted), typeof(TaskCancelled),
            typeof(TaskOverdue), typeof(TaskEscalated), typeof(TaskNotificationRequested),
        ],
        [WorkflowTopics.Jobs] = [typeof(JobCreated), typeof(JobCancelled)],
        [WorkflowTopics.Definitions] = [typeof(DefinitionPublished), typeof(DefinitionRetired)],
        [WorkflowTopics.Commands] =
        [
            typeof(StartCase), typeof(DeliverMessage), typeof(CompleteJob), typeof(FailJob), typeof(CancelCase),
            typeof(UpdateCaseVariables), typeof(UpsertPerson), typeof(SetAvailability),
        ],
    };

    /// <summary>The small records the lists carry: they travel inside an event or a command and belong to no topic.</summary>
    public static readonly Type[] Parts = [typeof(NotificationRecipient), typeof(PersonGroup), typeof(PersonManager)];

    public static Assembly Assembly => typeof(WorkflowTopics).Assembly;

    public static IEnumerable<Type> Events =>
        Topics.Where(topic => topic.Key != WorkflowTopics.Commands).SelectMany(topic => topic.Value);

    public static IEnumerable<Type> Commands => Topics[WorkflowTopics.Commands];

    /// <summary>Everything that has a sample: the events and the commands.</summary>
    public static IEnumerable<Type> Messages => Topics.SelectMany(topic => topic.Value);

    public static IEnumerable<Type> Records => Messages.Concat(Parts);

    public static Type Record(string name) => Records.Single(type => type.Name == name);

    public static string TopicOf(Type message) => Topics.Single(topic => topic.Value.Contains(message)).Key;

    /// <summary>The folder that holds Company.sln.</summary>
    public static string BackendRoot => FindBackendRoot();

    /// <summary>backend/Platform/Workflow/src/Workflow.Contracts.</summary>
    public static string ContractsSource => Path.Combine(BackendRoot, "Platform", "Workflow", "src", "Workflow.Contracts");

    /// <summary>Where the solution's event contract tests look for the samples: Samples/&lt;topic&gt;/&lt;record&gt;.json.</summary>
    public static string SamplesRoot => Path.Combine(ContractsSource, "Samples");

    public static string SamplePath(Type message) => Path.Combine(SamplesRoot, TopicOf(message), message.Name + ".json");

    /// <summary>True when the field may be null: "?" in the tables of the plan.</summary>
    public static bool IsOptional(ParameterInfo field) =>
        field.ParameterType.IsValueType
            ? Nullable.GetUnderlyingType(field.ParameterType) is not null
            : new NullabilityInfoContext().Create(field).ReadState == NullabilityState.Nullable;

    private static string FindBackendRoot()
    {
        // A build with --artifacts-path puts the test binaries outside the source tree; this variable then names it.
        if (Environment.GetEnvironmentVariable("COMPANY_BACKEND_ROOT") is { Length: > 0 } root)
        {
            return root;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Company.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Company.sln not found above " + AppContext.BaseDirectory);
    }
}
