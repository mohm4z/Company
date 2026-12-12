using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Integration.Connectors.Abstractions.Settings;

/// <summary>A problem with one settings field (<c>baseUrl</c>, <c>retry.maxAttempts</c>; empty for the whole object).</summary>
public sealed record SettingsError(string Field, string Message);

/// <summary>Settings that passed (typed value and their canonical JSON) or the field errors.</summary>
public sealed record SettingsValidationResult(object? Settings, string? Json, IReadOnlyList<SettingsError> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Validates a connection's settings against the connector's JSON Schema (<see cref="SettingsSchema"/>), then binds them
/// to the settings type (docs/plans/INTEGRATION-PLAN.md §10, §11). Outside Development every <c>format: uri</c> value must point
/// to one of <see cref="ConnectorDescriptor.AllowedHosts"/> (§14).
/// </summary>
public static class ConnectorSettings
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);

    /// <param name="enforceAllowedHosts">True outside Development.</param>
    public static SettingsValidationResult Validate(ConnectorDescriptor connector, JsonElement settings, bool enforceAllowedHosts)
    {
        ArgumentNullException.ThrowIfNull(connector);
        var schema = SettingsSchema.For(connector.SettingsType);
        var errors = new List<SettingsError>();
        ValidateNode(schema, settings, string.Empty, errors, enforceAllowedHosts ? connector.AllowedHosts : null);
        if (errors.Count > 0)
        {
            return new SettingsValidationResult(null, null, errors);
        }

        try
        {
            var value = settings.Deserialize(connector.SettingsType, SettingsSchema.SerializerOptions)
                ?? throw new JsonException("The settings are null.");
            return new SettingsValidationResult(value, JsonSerializer.Serialize(value, connector.SettingsType, SettingsSchema.SerializerOptions), []);
        }
        catch (JsonException exception)
        {
            // The schema already checks types and names; this catches what it cannot express. The exception message
            // names the path and the member, never a value.
            return new SettingsValidationResult(null, null, [new SettingsError(Field(exception.Path), "Value is not valid for this setting.")]);
        }
    }

    /// <summary>Validates stored settings JSON (as read from the database).</summary>
    public static SettingsValidationResult Validate(ConnectorDescriptor connector, string settingsJson, bool enforceAllowedHosts)
    {
        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            return Validate(connector, document.RootElement, enforceAllowedHosts);
        }
        catch (JsonException)
        {
            return new SettingsValidationResult(null, null, [new SettingsError(string.Empty, "Settings are not valid JSON.")]);
        }
    }

    /// <summary>True when <paramref name="host"/> is one of <paramref name="allowedHosts"/> (exact, or <c>*.suffix</c>).</summary>
    public static bool IsAllowedHost(string host, IReadOnlyList<string> allowedHosts) =>
        allowedHosts.Any(allowed => allowed.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase)
            : string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase));

    private static void ValidateNode(JsonNode? schemaNode, JsonElement value, string path, List<SettingsError> errors, IReadOnlyList<string>? allowedHosts)
    {
        if (schemaNode is JsonValue boolean && boolean.TryGetValue<bool>(out var allowed))
        {
            if (!allowed)
            {
                errors.Add(new SettingsError(path, "This setting is not allowed."));
            }

            return;
        }

        if (schemaNode is not JsonObject schema)
        {
            return;
        }

        if (schema["type"] is { } typeNode)
        {
            var types = typeNode is JsonArray array ? array.Select(t => t!.GetValue<string>()).ToList() : [typeNode.GetValue<string>()];
            if (!types.Any(type => Matches(type, value)))
            {
                errors.Add(new SettingsError(path, $"Must be {string.Join(" or ", types.Where(t => t != "null").DefaultIfEmpty("null"))}."));
                return;
            }
        }

        if (schema["enum"] is JsonArray options)
        {
            var actual = JsonNode.Parse(value.GetRawText());
            if (!options.Any(option => JsonNode.DeepEquals(option, actual)))
            {
                errors.Add(new SettingsError(path, $"Must be one of: {string.Join(", ", options.Select(o => o?.ToJsonString() ?? "null"))}."));
                return;
            }
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                ValidateString(schema, value.GetString()!, path, errors, allowedHosts);
                break;
            case JsonValueKind.Number:
                ValidateNumber(schema, value.GetDouble(), path, errors);
                break;
            case JsonValueKind.Object:
                ValidateObject(schema, value, path, errors, allowedHosts);
                break;
            case JsonValueKind.Array when schema["items"] is { } items:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    ValidateNode(items, item, $"{path}[{index++}]", errors, allowedHosts);
                }

                break;
        }
    }

    private static void ValidateString(JsonObject schema, string text, string path, List<SettingsError> errors, IReadOnlyList<string>? allowedHosts)
    {
        if (schema["minLength"]?.GetValue<int>() is { } min && text.Length < min)
        {
            errors.Add(new SettingsError(path, min == 1 ? "Required." : $"Must be at least {min} characters."));
            return;
        }

        if (schema["maxLength"]?.GetValue<int>() is { } max && text.Length > max)
        {
            errors.Add(new SettingsError(path, $"Must be at most {max} characters."));
        }

        if (schema["pattern"]?.GetValue<string>() is { } pattern)
        {
            bool matches;
            try
            {
                matches = Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant, PatternTimeout);
            }
            catch (RegexMatchTimeoutException)
            {
                matches = false;
            }

            if (!matches)
            {
                errors.Add(new SettingsError(path, "Has the wrong format."));
            }
        }

        if (schema["format"]?.GetValue<string>() == "uri")
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                errors.Add(new SettingsError(path, "Must be an absolute http or https URL."));
            }
            else if (allowedHosts is not null && !IsAllowedHost(uri.Host, allowedHosts))
            {
                errors.Add(new SettingsError(path, "This host is not allowed for this connector."));
            }
        }
    }

    private static void ValidateNumber(JsonObject schema, double number, string path, List<SettingsError> errors)
    {
        if (schema["minimum"]?.GetValue<double>() is { } min && number < min)
        {
            errors.Add(new SettingsError(path, $"Must be at least {min.ToString(CultureInfo.InvariantCulture)}."));
        }

        if (schema["maximum"]?.GetValue<double>() is { } max && number > max)
        {
            errors.Add(new SettingsError(path, $"Must be at most {max.ToString(CultureInfo.InvariantCulture)}."));
        }
    }

    private static void ValidateObject(JsonObject schema, JsonElement value, string path, List<SettingsError> errors, IReadOnlyList<string>? allowedHosts)
    {
        var properties = schema["properties"] as JsonObject;
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            present.Add(property.Name);
            var field = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
            if (properties?[property.Name] is { } propertySchema)
            {
                ValidateNode(propertySchema, property.Value, field, errors, allowedHosts);
            }
            else if (schema["additionalProperties"] is JsonValue additional && additional.TryGetValue<bool>(out var allowed) && !allowed)
            {
                errors.Add(new SettingsError(field, "Unknown setting."));
            }
        }

        if (schema["required"] is JsonArray required)
        {
            foreach (var name in required.Select(r => r!.GetValue<string>()).Where(n => !present.Contains(n)))
            {
                errors.Add(new SettingsError(path.Length == 0 ? name : $"{path}.{name}", "Required."));
            }
        }
    }

    private static bool Matches(string type, JsonElement value) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };

    /// <summary><c>$.retry.maxAttempts</c> → <c>retry.maxAttempts</c>.</summary>
    private static string Field(string? jsonPath) => jsonPath is null ? string.Empty : jsonPath.TrimStart('$').TrimStart('.');
}
