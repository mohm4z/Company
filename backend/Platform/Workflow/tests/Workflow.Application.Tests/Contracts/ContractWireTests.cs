using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Workflow.Application.Tests.Contracts;

/// <summary>
/// Every record of the contract crosses Kafka as the platform writes and reads it (docs/plans/WORKFLOW-PLAN.md §6.2, platform
/// contract rules): serialized by the outbox, deserialized by a consumer, with the same options on both sides. Nothing
/// of a record may be lost on the way, whatever its fields hold.
/// </summary>
public class ContractWireTests
{
    public static TheoryData<string> Records => [.. ContractCatalog.Records.Select(record => record.Name)];

    /// <summary>
    /// The options of these tests are the ones the platform's outbox and its consumers share. The second half says what
    /// they mean on the wire, so that a change of the platform's defaults is seen here: names in camel case, a null
    /// written as a null, an unknown field skipped by a reader.
    /// </summary>
    [Fact]
    public void The_wire_options_are_those_of_the_platform_outbox_and_inbox()
    {
        var headers = File.ReadAllText(Path.Combine(ContractCatalog.BackendRoot, "BuildingBlocks", "BB.Messaging", "MessageHeaders.cs"));

        Assert.Contains("JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);", headers, StringComparison.Ordinal);
        Assert.Same(JsonNamingPolicy.CamelCase, ContractCatalog.Wire.PropertyNamingPolicy);
        Assert.True(ContractCatalog.Wire.PropertyNameCaseInsensitive);
        Assert.Equal(JsonIgnoreCondition.Never, ContractCatalog.Wire.DefaultIgnoreCondition);
        Assert.Equal(JsonUnmappedMemberHandling.Skip, ContractCatalog.Wire.UnmappedMemberHandling);
    }

    [Theory]
    [MemberData(nameof(Records))]
    public void Every_record_survives_the_wire_with_every_field_set(string record) =>
        AssertSurvives(ContractCatalog.Record(record), optionals: true);

    [Theory]
    [MemberData(nameof(Records))]
    public void Every_record_survives_the_wire_with_every_optional_field_empty(string record) =>
        AssertSurvives(ContractCatalog.Record(record), optionals: false);

    [Theory]
    [MemberData(nameof(Records))]
    public void Every_field_is_written_under_its_camel_case_name_in_the_sequence_of_the_record(string record)
    {
        var type = ContractCatalog.Record(record);
        var seed = 0;

        var written = JsonNode.Parse(JsonSerializer.Serialize(Build(type, optionals: true, ref seed), type, ContractCatalog.Wire))!.AsObject();

        Assert.Equal(
            Fields(type).Select(field => JsonNamingPolicy.CamelCase.ConvertName(field.Name!)),
            written.Select(member => member.Key));
    }

    private static void AssertSurvives(Type record, bool optionals)
    {
        var seed = 0;
        var sent = Build(record, optionals, ref seed);

        var json = JsonSerializer.Serialize(sent, record, ContractCatalog.Wire);
        var received = JsonSerializer.Deserialize(json, record, ContractCatalog.Wire);

        AssertSame(sent, received, record.Name);
        Assert.Equal(json, JsonSerializer.Serialize(received, record, ContractCatalog.Wire));
    }

    private static ParameterInfo[] Fields(Type record) => Assert.Single(record.GetConstructors()).GetParameters();

    /// <summary>
    /// A value of the record with something in every field that a careless round trip would lose, or, with
    /// <paramref name="optionals"/> false, with every optional field left null.
    /// </summary>
    private static object Build(Type record, bool optionals, ref int seed)
    {
        var fields = Fields(record);
        var values = new object?[fields.Length];

        for (var index = 0; index < fields.Length; index++)
        {
            var type = fields[index].ParameterType;
            values[index] = ContractCatalog.IsOptional(fields[index]) && !optionals
                ? null
                : Value(Nullable.GetUnderlyingType(type) ?? type, fields[index].Name!, optionals, ref seed);
        }

        return Assert.Single(record.GetConstructors()).Invoke(values);
    }

    private static object Value(Type type, string name, bool optionals, ref int seed)
    {
        var number = ++seed;

        if (type == typeof(string))
        {
            // Two Arabic letters, and what a JSON writer has to escape: a quote, a backslash, markup, a line break.
            return $"{name} {number}: \u0646\u0635 \"quoted\" \\ <a&b>\n";
        }

        if (type == typeof(Guid))
        {
            return new Guid(number, 0x1a2b, 0x4c3d, 0x8e, 0x4f, 0x5a, 0x6b, 0x7c, 0x8d, 0x9e, 0x0f);
        }

        if (type == typeof(int))
        {
            return 1000 + number;
        }

        if (type == typeof(long))
        {
            // Past the 53 bits a double keeps: a reader that goes through a floating point number would change it.
            return (1L << 53) + (2 * number) + 1;
        }

        if (type == typeof(bool))
        {
            return true;
        }

        if (type == typeof(DateTime))
        {
            return new DateTime(2026, 12, 10, 8, 15, 2, DateTimeKind.Utc).AddTicks(1_234_567 + number);
        }

        if (type == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(2026, 12, 19, 21, 0, 0, TimeSpan.FromHours(3)).AddTicks(number);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var item = type.GetGenericArguments()[0];
            var list = Array.CreateInstance(item, 2);
            list.SetValue(Value(item, name, optionals, ref seed), 0);
            list.SetValue(Value(item, name, optionals, ref seed), 1);
            return list;
        }

        if (type.Assembly == ContractCatalog.Assembly)
        {
            return Build(type, optionals, ref seed);
        }

        throw new NotSupportedException($"{name} is a {type}: say here what value of it to send.");
    }

    private static void AssertSame(object? sent, object? received, string path)
    {
        switch (sent)
        {
            case null:
                Assert.True(received is null, $"{path} was sent as null and received as {received}.");
                break;
            case DateTime time:
                var read = Assert.IsType<DateTime>(received);
                Assert.Equal(time, read);
                Assert.Equal(DateTimeKind.Utc, read.Kind);
                break;
            case DateTimeOffset moment:
                Assert.True(
                    moment.EqualsExact(Assert.IsType<DateTimeOffset>(received)),
                    $"{path} was sent as {moment:O} and received as {received:O}.");
                break;
            case string or Guid or int or long or bool:
                Assert.Equal(sent, received);
                break;
            case IEnumerable list:
                var before = list.Cast<object?>().ToArray();
                var after = Assert.IsAssignableFrom<IEnumerable>(received).Cast<object?>().ToArray();
                Assert.Equal(before.Length, after.Length);
                for (var index = 0; index < before.Length; index++)
                {
                    AssertSame(before[index], after[index], $"{path}[{index}]");
                }

                break;
            default:
                Assert.IsType(sent.GetType(), received);
                foreach (var property in sent.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    AssertSame(property.GetValue(sent), property.GetValue(received), $"{path}.{property.Name}");
                }

                break;
        }
    }
}
