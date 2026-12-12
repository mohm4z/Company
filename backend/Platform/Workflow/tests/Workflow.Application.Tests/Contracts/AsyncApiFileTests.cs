using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Workflow.Contracts;

namespace Workflow.Application.Tests.Contracts;

/// <summary>
/// The messages of the service as one AsyncAPI document (docs/api/asyncapi.json): the five topics, every record
/// with its schema and its sample. The file is written from the contracts, and this test holds it against them, so
/// a record cannot change without the file. To write it again: run the tests with WORKFLOW_WRITE_API_FILES=1.
/// </summary>
public class AsyncApiFileTests
{
    private static readonly JsonSerializerOptions Schema = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    private static readonly JsonSerializerOptions Text = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Dictionary<string, string> About = new()
    {
        [WorkflowTopics.Cases] = "What happened to a case: started, moved, suspended, closed, and the commands the service refused. Key: the root case id; a refused command (CommandRejected) is answered under the key of that command, not of a case.",
        [WorkflowTopics.Tasks] = "What happened to a task of a person: created, assigned, released, completed, overdue, escalated. Key: the root case id.",
        [WorkflowTopics.Jobs] = "Work the service asks a client system to do, and its withdrawal. Key: the root case id.",
        [WorkflowTopics.Definitions] = "A definition version was published or retired. Key: the definition key.",
        [WorkflowTopics.Commands] = "What a client system asks the service to do. Key: the command key of the case (WorkflowKeys.Case), or of the person.",
    };

    public static string FilePath => Path.Combine(ContractCatalog.BackendRoot, "Platform", "Workflow", "docs", "api", "asyncapi.json");

    [Fact]
    public void The_file_says_what_the_contracts_say()
    {
        var built = Build().ToJsonString(Text).ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("WORKFLOW_WRITE_API_FILES") == "1")
        {
            File.WriteAllText(FilePath, built);
        }

        Assert.True(File.Exists(FilePath), $"{FilePath} is missing: run the tests once with WORKFLOW_WRITE_API_FILES=1.");
        Assert.Equal(built, File.ReadAllText(FilePath).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Every_topic_is_a_channel_and_every_record_a_message()
    {
        var document = Build();

        Assert.Equal(ContractCatalog.Topics.Keys.Order(), document["channels"]!.AsObject().Select(channel => channel.Key).Order());
        Assert.Equal(
            ContractCatalog.Messages.Select(type => type.Name).Order(),
            document["components"]!["messages"]!.AsObject().Select(message => message.Key).Order());
        Assert.Equal("receive", (string?)document["operations"]!["receiveCommands"]!["action"]);
    }

    private static JsonObject Build()
    {
        var channels = new JsonObject();
        var operations = new JsonObject();
        var messages = new JsonObject();
        foreach (var (topic, records) in ContractCatalog.Topics.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var named = new JsonObject();
            foreach (var record in records)
            {
                named[record.Name] = new JsonObject { ["$ref"] = $"#/components/messages/{record.Name}" };
                messages[record.Name] = new JsonObject
                {
                    ["name"] = record.Name,
                    ["title"] = record.Name,
                    ["contentType"] = "application/json",
                    ["headers"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["event-type"] = new JsonObject { ["type"] = "string", ["const"] = record.Name },
                            ["message-id"] = new JsonObject { ["type"] = "string", ["format"] = "uuid" },
                            ["traceparent"] = new JsonObject { ["type"] = "string" },
                        },
                    },
                    ["payload"] = Schema.GetJsonSchemaAsNode(record),
                    ["examples"] = new JsonArray(new JsonObject { ["payload"] = JsonNode.Parse(File.ReadAllText(ContractCatalog.SamplePath(record))) }),
                };
            }

            channels[topic] = new JsonObject { ["address"] = topic, ["description"] = About[topic], ["messages"] = named };
            var isCommands = topic == WorkflowTopics.Commands;
            var word = topic.Split('.')[1];
            operations[(isCommands ? "receive" : "send") + char.ToUpperInvariant(word[0]) + word[1..]] = new JsonObject
            {
                ["action"] = isCommands ? "receive" : "send",
                ["channel"] = new JsonObject { ["$ref"] = $"#/channels/{topic}" },
                ["summary"] = isCommands ? "The service reads the commands of its client systems." : "The service writes these events through its outbox, in the transaction of the change.",
            };
        }

        return new JsonObject
        {
            ["asyncapi"] = "3.0.0",
            ["info"] = new JsonObject
            {
                ["title"] = "Workflow service: messages",
                ["version"] = "1.0.0",
                ["description"] = "The Kafka topics of the Workflow service. Values are JSON (camelCase). Delivery is at least once: a reader drops what it has seen (message-id, or CaseSeq with CaseSeqGuard). CaseSeq counts the events of one case on one topic, from 1 and without a gap; each topic counts on its own. A reader skips an event-type it does not know.",
            },
            ["defaultContentType"] = "application/json",
            ["channels"] = channels,
            ["operations"] = operations,
            ["components"] = new JsonObject { ["messages"] = messages },
        };
    }
}
