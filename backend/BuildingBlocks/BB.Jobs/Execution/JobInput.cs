using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using BB.Jobs.History;

namespace BB.Jobs.Execution;

/// <summary>
/// A run's input as JSON (web defaults: camelCase, case-insensitive) and its checks: the definition's input type, and
/// the type's DataAnnotations rules (<c>[property: Range(1, 10_000)]</c> on a positional record). Applied when a run is
/// requested and again when it runs.
/// </summary>
public static class JobInput
{
    /// <summary>
    /// Unknown members are ignored: a run queued by a newer worker still runs on an older one (additive changes only).
    /// Enumerations are written by name (and read by name or number), as the management API shows them.
    /// </summary>
    public static JsonSerializerOptions SerializerOptions { get; } = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>The input as stored; <c>{}</c> (every default) for null. Throws <see cref="JobInputException"/> when it breaks a rule.</summary>
    public static string Serialize(Type inputType, object? input)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        if (input is null)
        {
            // Every default must be a valid input too.
            _ = Deserialize(inputType, "{}");
            return "{}";
        }

        if (!inputType.IsInstanceOfType(input))
        {
            throw new JobInputException($"The input must be a {inputType.Name}, not a {input.GetType().Name}.");
        }

        Validate(input);
        var json = JsonSerializer.Serialize(input, inputType, SerializerOptions);
        if (json.Length > JobRunConfiguration.InputJsonMaxLength)
        {
            throw new JobInputException($"The input is {json.Length} characters of JSON; at most {JobRunConfiguration.InputJsonMaxLength} are allowed.");
        }

        return json;
    }

    /// <summary>Reads stored (or requested) JSON as <paramref name="inputType"/> and checks its rules.</summary>
    public static object Deserialize(Type inputType, string? json)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        object? input;
        try
        {
            input = JsonSerializer.Deserialize(string.IsNullOrWhiteSpace(json) ? "{}" : json, inputType, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new JobInputException($"The input is not a valid {inputType.Name}: {ex.Message}", ex);
        }

        if (input is null)
        {
            throw new JobInputException($"The input must be a {inputType.Name} object, not null.");
        }

        Validate(input);
        return input;
    }

    private static void Validate(object input)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true))
        {
            throw new JobInputException("The input is not valid: " + string.Join(" ", results.Select(r => r.ErrorMessage)));
        }
    }
}
