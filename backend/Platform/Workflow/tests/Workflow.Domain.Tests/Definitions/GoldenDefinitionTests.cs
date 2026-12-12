using System.Text.Json;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Validation;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Definitions;

public sealed class GoldenDefinitionTests
{
    [Theory]
    [InlineData("buying.purchase-approval")]
    [InlineData("people.leave-request")]
    [InlineData("people.balance-check")]
    public void Golden_definition_publishes_without_findings(string key)
    {
        var read = DefinitionParser.Parse(GoldenDocuments.Read(key));
        Assert.True(read.IsSuccess, string.Join(Environment.NewLine, read.Findings));
        var report = DefinitionValidator.Validate(read.Document, GoldenDocuments.Catalog);
        Assert.True(report.Findings.Count == 0, string.Join(Environment.NewLine, report.Findings));
    }

    [Fact]
    public void Published_schema_declares_every_property_the_parser_accepts()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Definitions", "definition.schema.v1.json")));
        var root = schema.RootElement;
        var defs = root.GetProperty("$defs");
        foreach (var entry in DefinitionVocabulary.Objects)
        {
            var shape = entry.Name == "DefinitionDocument" ? root : defs.EnumerateObject()
                .Single(item => item.Value.TryGetProperty("title", out var title) && title.GetString() == entry.Name).Value;
            var variants = shape.TryGetProperty("oneOf", out var choices) ? choices.EnumerateArray().ToArray() : [shape];
            var properties = variants.SelectMany(v => v.GetProperty("properties").EnumerateObject())
                .Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            Assert.True(properties.SetEquals(entry.Properties), entry.Name + ": " + string.Join(", ", properties));
        }
    }
}
