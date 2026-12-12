using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Integration.Connectors.Abstractions.Settings;

/// <summary>
/// The JSON Schema of a connector's settings type (docs/plans/INTEGRATION-PLAN.md §6), made with <see cref="JsonSchemaExporter"/>
/// and enriched from data annotations, so one record drives the dashboard form and the server-side validation
/// (<see cref="ConnectorSettings.Validate"/>):
/// <list type="bullet">
/// <item><c>[Required]</c> (or a C# <c>required</c> member) → <c>required</c>; a required string also gets <c>minLength: 1</c>;</item>
/// <item><c>[StringLength]</c>, <c>[MinLength]</c>, <c>[MaxLength]</c> → <c>minLength</c> / <c>maxLength</c>;</item>
/// <item><c>[Range]</c> → <c>minimum</c> / <c>maximum</c>; <c>[RegularExpression]</c> → <c>pattern</c>;</item>
/// <item><c>[Url]</c> → <c>format: uri</c> (absolute http or https; checked against the connector's allowed hosts);</item>
/// <item><c>[Description]</c> → <c>description</c>; every object gets <c>additionalProperties: false</c>.</item>
/// </list>
/// Property names are camelCase; enums are strings.
/// </summary>
public static class SettingsSchema
{
    private static readonly ConcurrentDictionary<Type, string> Cache = new();

    /// <summary>How settings are read and written (camelCase, strict: unknown members, nulls in non-nullable members and missing required members fail).</summary>
    public static JsonSerializerOptions SerializerOptions { get; } = CreateOptions();

    /// <summary>A fresh copy of the schema of <paramref name="settingsType"/> (the caller may change it).</summary>
    public static JsonObject For(Type settingsType)
    {
        ArgumentNullException.ThrowIfNull(settingsType);
        var text = Cache.GetOrAdd(settingsType, static type => Export(type).ToJsonString());
        return JsonNode.Parse(text)!.AsObject();
    }

    private static JsonObject Export(Type type)
    {
        var node = SerializerOptions.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = Transform,
        });
        if (node is not JsonObject schema || !IsObjectType(schema))
        {
            throw new InvalidOperationException($"Connector settings type {type.Name} must be a record or class with properties (a JSON object).");
        }

        schema["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        if (type.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false) is [DescriptionAttribute description, ..])
        {
            schema["description"] = description.Description;
        }

        return schema;
    }

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode node)
    {
        if (node is not JsonObject schema)
        {
            return node;
        }

        if (context.PropertyInfo?.AttributeProvider is { } provider)
        {
            foreach (var attribute in provider.GetCustomAttributes(inherit: true))
            {
                Apply(schema, attribute);
            }
        }

        if (context.TypeInfo.Kind == JsonTypeInfoKind.Object && schema["properties"] is JsonObject)
        {
            schema["additionalProperties"] = false;
            var required = schema["required"] as JsonArray ?? [];
            foreach (var property in context.TypeInfo.Properties)
            {
                var isRequired = property.IsRequired
                    || property.AttributeProvider?.GetCustomAttributes(typeof(RequiredAttribute), inherit: true).Length > 0;
                if (isRequired && !required.Any(r => r?.GetValue<string>() == property.Name))
                {
                    required.Add(property.Name);
                }
            }

            if (required.Count > 0)
            {
                schema["required"] = required;
            }
        }

        return schema;
    }

    private static void Apply(JsonObject schema, object attribute)
    {
        switch (attribute)
        {
            case DescriptionAttribute description:
                schema["description"] = description.Description;
                break;
            case RequiredAttribute { AllowEmptyStrings: false } when AllowsType(schema, "string"):
                schema["minLength"] = Math.Max(1, schema["minLength"]?.GetValue<int>() ?? 0);
                break;
            case StringLengthAttribute length:
                schema["maxLength"] = length.MaximumLength;
                if (length.MinimumLength > 0)
                {
                    schema["minLength"] = length.MinimumLength;
                }

                break;
            case MinLengthAttribute min when AllowsType(schema, "string"):
                schema["minLength"] = min.Length;
                break;
            case MaxLengthAttribute max when AllowsType(schema, "string"):
                schema["maxLength"] = max.Length;
                break;
            case RangeAttribute range:
                schema["minimum"] = Convert.ToDouble(range.Minimum, CultureInfo.InvariantCulture);
                schema["maximum"] = Convert.ToDouble(range.Maximum, CultureInfo.InvariantCulture);
                break;
            case RegularExpressionAttribute regex:
                schema["pattern"] = regex.Pattern;
                break;
            case UrlAttribute:
                schema["format"] = "uri";
                break;
        }
    }

    internal static bool AllowsType(JsonObject schema, string type) => schema["type"] switch
    {
        JsonArray types => types.Any(t => t?.GetValue<string>() == type),
        JsonValue value => value.GetValue<string>() == type,
        _ => false,
    };

    private static bool IsObjectType(JsonObject schema) => AllowsType(schema, "object") && schema["properties"] is JsonObject;

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            NumberHandling = JsonNumberHandling.Strict,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly();
        return options;
    }
}
