using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Workflow.Contracts;
using Workflow.Contracts.Events;

namespace Workflow.Application.Tests.Contracts;

/// <summary>
/// The baseline samples of the contract (docs/plans/WORKFLOW-PLAN.md §6.2, platform contract rules, and §9 invariant 15) and
/// the topic each record belongs to. A sample is what another team reads first and what the solution's compatibility
/// tests hold every later version of a record against, so it shows every field of its record with a value, under the
/// topic the plan gives the record.
/// </summary>
public partial class ContractSamplesTests
{
    /// <summary>A root case has no parent and runs no branch.</summary>
    private static readonly string[] OfARoot = ["ParentCaseId", "BranchCode"];

    /// <summary>
    /// The fields a sample leaves null on purpose. Every other field of every sample holds a value that is not the
    /// default of its type, so a field that was forgotten or misspelled in a sample cannot pass for an empty one.
    /// </summary>
    private static readonly Dictionary<string, string[]> LeftNull = new()
    {
        ["CaseStarted"] = OfARoot,
        ["CaseCompleted"] = OfARoot,
        ["CaseCancelled"] = OfARoot,
        ["CaseStepChanged"] = OfARoot,
        ["CaseSuspended"] = OfARoot,
        ["CaseVersionChanged"] = OfARoot,
        ["CaseIncidentRaised"] = OfARoot,
        ["CaseIncidentResolved"] = OfARoot,
        ["CaseSignalRaised"] = OfARoot,
        ["TaskAssigned"] = OfARoot,
        ["TaskCompleted"] = OfARoot,
        ["TaskOverdue"] = OfARoot,
        ["TaskEscalated"] = OfARoot,
        ["TaskNotificationRequested"] = OfARoot,
        ["JobCreated"] = OfARoot,
        ["JobCancelled"] = OfARoot,

        // A command names its case one way: by id, or by definition key and business key.
        ["DeliverMessage"] = ["CaseId"],
        ["UpdateCaseVariables"] = ["CaseId"],
        ["CancelCase"] = ["DefinitionKey", "BusinessKey", "Scope"],
    };

    public static TheoryData<string> EventNames => [.. ContractCatalog.Events.Select(record => record.Name)];

    public static TheoryData<string> CommandNames => [.. ContractCatalog.Commands.Select(record => record.Name)];

    public static TheoryData<string> MessageNames => [.. ContractCatalog.Messages.Select(record => record.Name)];

    [Theory]
    [MemberData(nameof(EventNames))]
    public void events_match_their_samples(string record) => AssertMatchesItsSample(ContractCatalog.Record(record));

    [Theory]
    [MemberData(nameof(CommandNames))]
    public void Commands_match_their_samples(string record) => AssertMatchesItsSample(ContractCatalog.Record(record));

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void Every_time_in_a_sample_is_UTC(string record)
    {
        var message = ContractCatalog.Record(record);
        var sample = Read(message);

        foreach (var property in message.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            switch (property.GetValue(sample))
            {
                case DateTime time:
                    Assert.True(time.Kind == DateTimeKind.Utc, $"{record}.{property.Name} is not written with a Z.");
                    break;
                case DateTimeOffset moment:
                    Assert.True(moment.Offset == TimeSpan.Zero, $"{record}.{property.Name} is not written with the offset +00:00.");
                    break;
            }
        }
    }

    /// <summary>
    /// A sample is keyed as its record would be: the commands and the events of a case tree by the key of the tree,
    /// a directory command by its subject. And a case is its own root exactly when it has no parent.
    /// </summary>
    [Theory]
    [MemberData(nameof(MessageNames))]
    public void Every_sample_carries_the_key_the_plan_gives_its_record(string record)
    {
        var sample = Read(ContractCatalog.Record(record));

        if (Value<string>(sample, "DefinitionKey") is { } definitionKey && Value<string>(sample, "BusinessKey") is { } businessKey
            && Value<string>(sample, "CommandKey") is { } commandKey)
        {
            Assert.Equal(WorkflowKeys.Case(definitionKey, businessKey), commandKey);
        }

        if (Value<Guid?>(sample, "Subject") is { } subject)
        {
            Assert.Equal(WorkflowKeys.Person(subject), Value<string>(sample, "CommandKey"));
        }

        if (Value<Guid?>(sample, "RootCaseId") is { } rootCaseId)
        {
            Assert.Equal(Value<Guid?>(sample, "ParentCaseId") is null, Value<Guid?>(sample, "CaseId") == rootCaseId);
        }
    }

    [Fact]
    public void Every_event_name_is_assigned_to_exactly_one_topic()
    {
        var events = ContractCatalog.Assembly.GetExportedTypes()
            .Where(type => type.Namespace == typeof(CaseStarted).Namespace && type.GetProperty("OccurredAtUtc") is not null)
            .Select(type => type.Name);

        Assert.Equal(
            events.Order(StringComparer.Ordinal),
            ContractCatalog.Events.Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_command_is_assigned_to_the_commands_topic()
    {
        var commands = ContractCatalog.Assembly.GetExportedTypes()
            .Where(type => type.GetProperty("CommandId") is not null && type.GetProperty("OccurredAtUtc") is null)
            .Select(type => type.Name);

        Assert.Equal(
            commands.Order(StringComparer.Ordinal),
            ContractCatalog.Commands.Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_topics_are_the_constants_of_WorkflowTopics()
    {
        var constants = typeof(WorkflowTopics).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.Equal(constants.Order(StringComparer.Ordinal), ContractCatalog.Topics.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The folder of a sample is its topic for the solution's event contract tests: one sample for every event and
    /// every command, under its own topic, and no other file.
    /// </summary>
    [Fact]
    public void Every_record_has_one_sample_in_the_folder_of_its_topic_and_nothing_else_lies_there()
    {
        var expected = ContractCatalog.Messages.Select(message => $"{ContractCatalog.TopicOf(message)}/{message.Name}.json");
        var found = Directory.EnumerateFiles(ContractCatalog.SamplesRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(ContractCatalog.SamplesRoot, path).Replace('\\', '/'));

        Assert.Equal(expected.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// WorkflowTopics.cs is where a reader of the contract learns which record goes to which topic: the comment of each
    /// constant names its records, each of them once and under no other constant.
    /// </summary>
    [Fact]
    public void WorkflowTopics_names_every_record_under_its_topic()
    {
        var source = File.ReadAllText(Path.Combine(ContractCatalog.ContractsSource, "WorkflowTopics.cs"));
        var messages = ContractCatalog.Messages.Select(message => message.Name).ToHashSet(StringComparer.Ordinal);

        var named = TopicConstant().Matches(source).ToDictionary(
            constant => constant.Groups["topic"].Value,
            constant => RecordReference().Matches(constant.Groups["comment"].Value)
                .Select(reference => reference.Groups["record"].Value)
                .Where(messages.Contains)
                .Order(StringComparer.Ordinal)
                .ToArray());

        Assert.Equal(ContractCatalog.Topics.Keys.Order(StringComparer.Ordinal), named.Keys.Order(StringComparer.Ordinal));
        Assert.All(ContractCatalog.Topics, topic =>
            Assert.Equal(topic.Value.Select(message => message.Name).Order(StringComparer.Ordinal), named[topic.Key]));
    }

    private static void AssertMatchesItsSample(Type message)
    {
        var text = File.ReadAllText(SampleOf(message));
        var sample = Read(message);

        Assert.Equal(
            LeftNull.GetValueOrDefault(message.Name, []).Order(StringComparer.Ordinal),
            Unset(sample, "").Order(StringComparer.Ordinal));

        // The same JSON: the same members in the same sequence with the same values.
        Assert.Equal(Rewritten(text), Rewritten(JsonSerializer.Serialize(sample, message, ContractCatalog.Wire)));
    }

    /// <summary>
    /// A JSON text as one writer writes it. White space and the way a character is escaped are not part of what a
    /// sample says — the file shows Arabic and "+00:00" as they are, the serializer escapes the one and not the other —
    /// so both sides of the comparison pass through here.
    /// </summary>
    private static string Rewritten(string json) => JsonNode.Parse(json)!.ToJsonString(ContractCatalog.Wire);

    private static string SampleOf(Type message)
    {
        var path = ContractCatalog.SamplePath(message);

        Assert.True(File.Exists(path), $"{message.Name} has no sample at {path}.");
        return path;
    }

    private static object Read(Type message)
    {
        var sample = JsonSerializer.Deserialize(File.ReadAllText(SampleOf(message)), message, ContractCatalog.Wire);

        Assert.NotNull(sample);
        return sample;
    }

    private static T? Value<T>(object sample, string property) => (T?)sample.GetType().GetProperty(property)?.GetValue(sample);

    /// <summary>
    /// The fields of a record that hold nothing: a null, the default of a value type, an empty text or an empty list.
    /// The items of a list are read the same way.
    /// </summary>
    private static IEnumerable<string> Unset(object record, string path)
    {
        foreach (var property in record.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            foreach (var unset in UnsetIn(property.GetValue(record), path + property.Name))
            {
                yield return unset;
            }
        }
    }

    private static IEnumerable<string> UnsetIn(object? value, string path)
    {
        switch (value)
        {
            case null:
            case string { Length: 0 }:
            case ValueType scalar when scalar.Equals(Activator.CreateInstance(scalar.GetType())):
                yield return path;
                break;
            case string or ValueType:
                break;
            case IEnumerable list:
                var items = list.Cast<object?>().ToArray();
                if (items.Length == 0)
                {
                    yield return path;
                }

                foreach (var unset in items.SelectMany((item, index) => UnsetIn(item, $"{path}[{index}]")))
                {
                    yield return unset;
                }

                break;
            default:
                foreach (var unset in Unset(value, path + "."))
                {
                    yield return unset;
                }

                break;
        }
    }

    /// <summary>A constant of WorkflowTopics with the comment above it.</summary>
    [GeneratedRegex(@"(?<comment>(?:^[ \t]*///.*\r?\n)+)^[ \t]*public const string \w+ = ""(?<topic>[^""]+)"";", RegexOptions.Multiline)]
    private static partial Regex TopicConstant();

    /// <summary>A record a comment refers to: cref="Events.CaseStarted", cref="Workflow.Contracts.Commands.StartCase".</summary>
    [GeneratedRegex(@"cref=""(?:Workflow\.Contracts\.)?(?:Events|Commands)\.(?<record>\w+)""")]
    private static partial Regex RecordReference();
}
