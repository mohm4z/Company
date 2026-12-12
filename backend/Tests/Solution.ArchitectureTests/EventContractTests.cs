using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BB.Messaging;

namespace Solution.ArchitectureTests;

/// <summary>
/// Round-3 B-05 (docs/reference/EVENT-COMPATIBILITY.md). Each event on Kafka has a baseline sample payload in its producer's
/// contracts project, <c>Samples/&lt;topic&gt;/&lt;EventType&gt;.json</c>: the oldest shape that can still be on the
/// topic. The current contract must read it (old messages, new consumer), write every field of it (new producer, old
/// consumer), and ignore fields it does not know (a field a newer producer added). Every consumer's event type has one.
/// </summary>
public sealed partial class EventContractTests
{
    private static readonly Assembly[] ContractAssemblies =
    [
        typeof(Inventory.Contracts.Topics).Assembly,
        typeof(Identity.Contracts.Topics).Assembly,
        typeof(AuthZ.Contracts.Topics).Assembly,
        typeof(Audit.Contracts.Topics).Assembly,
        typeof(Notification.Contracts.RealtimeTopics).Assembly,
        typeof(Workflow.Contracts.WorkflowTopics).Assembly,
    ];

    private static readonly JsonSerializerOptions Json = MessageHeaders.JsonOptions;

    private static readonly NullabilityInfoContext Nullability = new();

    [GeneratedRegex(@"^[a-z]+\.[a-z][a-z.-]*\.v[1-9][0-9]*$")]
    private static partial Regex VersionedTopic();

    [GeneratedRegex(@"(?:case nameof\(|(?:Read|Deserialize)<)(?<type>[A-Z]\w+)")]
    private static partial Regex ConsumedType();

    public static TheoryData<string> Samples()
    {
        var data = new TheoryData<string>();
        foreach (var sample in AllSamples())
        {
            data.Add(sample.Key);
        }

        return data;
    }

    [Fact]
    public void Every_topic_name_ends_in_its_version()
    {
        var topics = TopicNames().ToList();

        Assert.NotEmpty(topics);
        Assert.All(topics, topic => Assert.Matches(VersionedTopic(), topic));
    }

    [Fact]
    public void Every_sample_is_named_after_a_topic_and_an_event_of_its_producer()
    {
        var samples = AllSamples().Values.ToList();
        Assert.NotEmpty(samples);

        foreach (var sample in samples)
        {
            Assert.True(
                TopicNames(sample.Assembly).Contains(sample.Topic),
                $"{sample.Key}: no topic named {sample.Topic} in {sample.Assembly.GetName().Name}.");
        }
    }

    [Fact]
    public void Every_event_a_consumer_reads_has_a_sample()
    {
        var consumers = Directory.EnumerateFiles(SourceTree.BackendRoot, "*Consumer.cs", SearchOption.AllDirectories)
            .Where(path => path.Contains($"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        var sampled = AllSamples().Values.Select(sample => sample.Type.Name).ToHashSet();
        var eventTypes = ContractAssemblies.SelectMany(assembly => assembly.GetExportedTypes()).Select(type => type.Name).ToHashSet();

        var read = consumers
            .SelectMany(path => ConsumedType().Matches(File.ReadAllText(path)).Select(match => (File: Path.GetFileName(path), Type: match.Groups["type"].Value)))
            .Where(read => eventTypes.Contains(read.Type))
            .Distinct()
            .ToList();

        Assert.NotEmpty(read);
        var missing = read.Where(entry => !sampled.Contains(entry.Type)).Select(entry => $"{entry.File}: {entry.Type}").ToList();
        Assert.True(missing.Count == 0, "Events read without a sample payload: " + string.Join(", ", missing));
    }

    [Fact]
    public void Consumers_skip_fields_they_do_not_know()
    {
        Assert.Equal(JsonUnmappedMemberHandling.Skip, Json.UnmappedMemberHandling);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void The_contract_reads_the_sample_and_writes_every_field_of_it(string key)
    {
        var sample = AllSamples()[key];
        var payload = JsonNode.Parse(File.ReadAllText(sample.Path))!;

        var problems = new List<string>();
        CheckShape(payload, sample.Type, "$", problems);
        Assert.True(problems.Count == 0, $"{key} is not compatible with {sample.Type.FullName}:\n" + string.Join("\n", problems));

        var read = payload.Deserialize(sample.Type, Json);
        Assert.NotNull(read);

        var written = JsonSerializer.SerializeToNode(read, sample.Type, Json)!;
        var lost = new List<string>();
        CheckContains(written, payload, "$", lost);
        Assert.True(lost.Count == 0, $"{key}: the current contract does not write back: " + string.Join(", ", lost));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void The_contract_reads_the_sample_with_fields_added_by_a_newer_producer(string key)
    {
        var sample = AllSamples()[key];
        var payload = JsonNode.Parse(File.ReadAllText(sample.Path))!;
        var extended = payload.DeepClone();
        AddUnknownFields(extended);

        var read = extended.Deserialize(sample.Type, Json);

        Assert.NotNull(read);
        Assert.True(
            JsonNode.DeepEquals(JsonSerializer.SerializeToNode(payload.Deserialize(sample.Type, Json), sample.Type, Json), JsonSerializer.SerializeToNode(read, sample.Type, Json)),
            $"{key}: an unknown field changed what was read.");
    }

    /// <summary>
    /// Every field of the sample is a property of the type (nothing removed or renamed), every property the sample
    /// lacks is optional (a field added within the version), and no required value is null.
    /// </summary>
    private static void CheckShape(JsonNode? node, Type type, string path, List<string> problems)
    {
        if (ElementType(type) is { } element)
        {
            if (node is not JsonArray array)
            {
                problems.Add($"{path}: expected an array.");
                return;
            }

            if (array.Count == 0 && IsContract(element))
            {
                problems.Add($"{path}: give the sample at least one item, so the items are checked too.");
            }

            for (var i = 0; i < array.Count; i++)
            {
                CheckShape(array[i], element, $"{path}[{i}]", problems);
            }

            return;
        }

        if (!IsContract(type))
        {
            return;
        }

        if (node is not JsonObject json)
        {
            problems.Add($"{path}: expected an object ({type.Name}).");
            return;
        }

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .ToDictionary(property => Json.PropertyNamingPolicy!.ConvertName(property.Name), StringComparer.Ordinal);
        var optional = OptionalParameters(type);

        foreach (var (name, _) in json)
        {
            if (!properties.ContainsKey(name))
            {
                problems.Add($"{path}.{name}: in the sample but not in {type.Name}. A field is never removed or renamed within a version.");
            }
        }

        foreach (var (name, property) in properties)
        {
            var nullable = IsNullable(property);
            if (!json.TryGetPropertyValue(name, out var value))
            {
                if (!nullable && !optional.Contains(property.Name))
                {
                    problems.Add($"{path}.{name}: {type.Name}.{property.Name} is required but older messages do not have it. A field added within a version is nullable or has a default.");
                }

                continue;
            }

            if (value is null)
            {
                if (!nullable)
                {
                    problems.Add($"{path}.{name}: null, but {type.Name}.{property.Name} is not nullable.");
                }

                continue;
            }

            CheckShape(value, property.PropertyType, $"{path}.{name}", problems);
        }
    }

    /// <summary>Every field of <paramref name="expected"/> is in <paramref name="actual"/> with the same value.</summary>
    private static void CheckContains(JsonNode? actual, JsonNode? expected, string path, List<string> lost)
    {
        switch (expected)
        {
            case JsonObject expectedObject:
                if (actual is not JsonObject actualObject)
                {
                    lost.Add(path);
                    return;
                }

                foreach (var (name, value) in expectedObject)
                {
                    if (!actualObject.TryGetPropertyValue(name, out var actualValue))
                    {
                        lost.Add($"{path}.{name}");
                        continue;
                    }

                    CheckContains(actualValue, value, $"{path}.{name}", lost);
                }

                break;
            case JsonArray expectedArray:
                if (actual is not JsonArray actualArray || actualArray.Count != expectedArray.Count)
                {
                    lost.Add(path);
                    return;
                }

                for (var i = 0; i < expectedArray.Count; i++)
                {
                    CheckContains(actualArray[i], expectedArray[i], $"{path}[{i}]", lost);
                }

                break;
            default:
                if (!JsonNode.DeepEquals(actual, expected))
                {
                    lost.Add($"{path} ({expected?.ToJsonString()} became {actual?.ToJsonString() ?? "null"})");
                }

                break;
        }
    }

    private static void AddUnknownFields(JsonNode node)
    {
        switch (node)
        {
            case JsonObject json:
                foreach (var (_, value) in json.ToList())
                {
                    if (value is not null)
                    {
                        AddUnknownFields(value);
                    }
                }

                json["fieldAddedLater"] = new JsonObject { ["nested"] = new JsonArray(1, "two") };
                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    if (item is not null)
                    {
                        AddUnknownFields(item);
                    }
                }

                break;
        }
    }

    private static bool IsContract(Type type) => ContractAssemblies.Contains(type.Assembly);

    private static Type? ElementType(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        return type.IsArray
            ? type.GetElementType()
            : type.GetInterfaces().Append(type)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];
    }

    private static bool IsNullable(PropertyInfo property) =>
        Nullable.GetUnderlyingType(property.PropertyType) is not null
        || (!property.PropertyType.IsValueType && Nullability.Create(property).ReadState == NullabilityState.Nullable);

    /// <summary>Constructor parameters with a default value: a missing field gets that default.</summary>
    private static HashSet<string> OptionalParameters(Type type) =>
        type.GetConstructors()
            .SelectMany(constructor => constructor.GetParameters())
            .Where(parameter => parameter.HasDefaultValue)
            .Select(parameter => parameter.Name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> TopicNames() => ContractAssemblies.SelectMany(TopicNames);

    private static IEnumerable<string> TopicNames(Assembly assembly) =>
        assembly.GetExportedTypes()
            .Where(type => type.Name.EndsWith("Topics", StringComparison.Ordinal) && type.IsAbstract && type.IsSealed)
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(field => field.IsLiteral && field.FieldType == typeof(string) && field.Name != "Prefix")
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(value => value.Count(c => c == '.') >= 2);

    private sealed record Sample(string Key, string Path, string Topic, Type Type, Assembly Assembly);

    private static Dictionary<string, Sample> AllSamples()
    {
        var samples = new Dictionary<string, Sample>(StringComparer.Ordinal);
        foreach (var assembly in ContractAssemblies)
        {
            var name = assembly.GetName().Name!;
            var project = Directory.EnumerateFiles(SourceTree.BackendRoot, name + ".csproj", SearchOption.AllDirectories).Single();
            var folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(project)!, "Samples");
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
            {
                var topic = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file)!);
                var eventType = System.IO.Path.GetFileNameWithoutExtension(file);
                var types = assembly.GetExportedTypes().Where(type => type.Name == eventType).ToList();
                Assert.True(types.Count == 1, $"{name}/Samples/{topic}/{eventType}.json: no single event type {eventType} in {name}.");
                var key = $"{topic}/{eventType}";
                samples.Add(key, new Sample(key, file, topic, types[0], assembly));
            }
        }

        return samples;
    }
}
