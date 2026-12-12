using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;

namespace Integration.Infrastructure.Invocation;

/// <summary>
/// Request and response bodies for the calls log (docs/plans/INTEGRATION-PLAN.md D19, §14): the contract message as protobuf
/// JSON, with every property named in the connector's sensitive fields (and every tax number) masked to its last four
/// characters, capped by the calls log at 16 KB.
/// </summary>
internal static class PayloadMasker
{
    private const int Visible = 4;

    /// <summary>Always masked, whatever the connector declares (§14: national ids and tax numbers).</summary>
    private static readonly string[] AlwaysMasked = ["taxNumber", "nationalId"];

    private static readonly JsonFormatter Formatter = new(JsonFormatter.Settings.Default.WithFormatDefaultValues(false));

    public static string? Mask(IMessage? message, IReadOnlyCollection<string> sensitiveFields)
    {
        if (message is null)
        {
            return null;
        }

        var node = JsonNode.Parse(Formatter.Format(message));
        if (node is null)
        {
            return null;
        }

        var names = new HashSet<string>(sensitiveFields.Concat(AlwaysMasked), StringComparer.OrdinalIgnoreCase);
        Walk(node, names);
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    /// <summary>
    /// A JSON text (a stored partner webhook) with the same masking; text that is not JSON is not shown (only its length).
    /// </summary>
    public static string MaskJson(string json, IReadOnlyCollection<string> sensitiveFields)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return $"(not JSON, {json.Length} characters, not shown)";
        }

        if (node is null)
        {
            return "null";
        }

        Walk(node, new HashSet<string>(sensitiveFields.Concat(AlwaysMasked), StringComparer.OrdinalIgnoreCase));
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    /// <summary>The last four characters stay; the rest become '*'. Short values are masked completely.</summary>
    public static string MaskValue(string value) =>
        value.Length <= Visible ? new string('*', value.Length) : new string('*', value.Length - Visible) + value[^Visible..];

    private static void Walk(JsonNode node, HashSet<string> names)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, child) in obj.ToList())
                {
                    if (child is null)
                    {
                        continue;
                    }

                    if (names.Contains(name))
                    {
                        obj[name] = child is JsonValue value && value.TryGetValue<string>(out var text) ? MaskValue(text) : "***";
                    }
                    else
                    {
                        Walk(child, names);
                    }
                }

                break;
            case JsonArray array:
                foreach (var child in array.OfType<JsonNode>())
                {
                    Walk(child, names);
                }

                break;
        }
    }
}
