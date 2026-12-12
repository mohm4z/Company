using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BB.Jobs.Execution;

namespace BB.Jobs.Management;

/// <summary>
/// A definition's input type as the management API shows it (<see cref="JobInputFieldDto"/>, the run form of the UI) and
/// checks it: an operator's <c>input</c> object is read strictly (only the type's fields, numbers as numbers, required
/// fields present) and validated with the type's DataAnnotations, every error keyed by its field
/// (<c>input.olderThanDays</c>). The dispatcher checks the stored input again when the run starts (<see cref="JobInput"/>).
/// </summary>
internal static class JobInputSchema
{
    /// <summary>Prefix of the error keys of input fields in a 400 response.</summary>
    public const string ErrorKeyPrefix = "input.";

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<Field>> Cache = new();

    /// <summary>
    /// Like <see cref="JobInput.SerializerOptions"/>, but numbers must be numbers, enumerations names, and required members
    /// present.
    /// </summary>
    private static readonly JsonSerializerOptions StrictOptions = Strict();

    private static JsonSerializerOptions Strict()
    {
        var options = new JsonSerializerOptions(JobInput.SerializerOptions)
        {
            NumberHandling = JsonNumberHandling.Strict,
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
        };
        options.Converters.Clear();
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }

    public static IReadOnlyList<JobInputFieldDto> Describe(Type inputType) => [.. Fields(inputType).Select(f => f.Dto)];

    /// <summary>
    /// Reads <paramref name="input"/> (a JSON object, or null for every default) as <paramref name="inputType"/>. Returns
    /// the input, or the errors keyed by field.
    /// </summary>
    public static (object? Input, Dictionary<string, string[]> Errors) Read(Type inputType, JsonElement? input)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string key, string message)
        {
            if (!errors.TryGetValue(key, out var list))
            {
                errors[key] = list = [];
            }

            list.Add(message);
        }

        var fields = Fields(inputType);
        var json = input is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value ? value : (JsonElement?)null;
        if (json is { ValueKind: not JsonValueKind.Object })
        {
            Add("input", "The input must be a JSON object.");
            return (null, Done(errors));
        }

        var given = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (json is { } body)
        {
            foreach (var property in body.EnumerateObject())
            {
                var field = fields.FirstOrDefault(f => string.Equals(f.Dto.Name, property.Name, StringComparison.OrdinalIgnoreCase));
                if (field is null)
                {
                    Add(ErrorKeyPrefix + property.Name, $"'{property.Name}' is not a field of this job's input.");
                    continue;
                }

                given.Add(field.Dto.Name);
                if (property.Value.ValueKind == JsonValueKind.Null && !field.Dto.Nullable)
                {
                    Add(ErrorKeyPrefix + field.Dto.Name, "The field cannot be null.");
                }
            }
        }

        foreach (var field in fields.Where(f => f.Dto.Required && !given.Contains(f.Dto.Name)))
        {
            Add(ErrorKeyPrefix + field.Dto.Name, "The field is required.");
        }

        if (errors.Count > 0)
        {
            return (null, Done(errors));
        }

        object? result;
        try
        {
            result = JsonSerializer.Deserialize(json?.GetRawText() ?? "{}", inputType, StrictOptions);
        }
        catch (JsonException ex)
        {
            var name = FieldOfPath(ex.Path);
            var field = fields.FirstOrDefault(f => string.Equals(f.Dto.Name, name, StringComparison.OrdinalIgnoreCase));
            Add(field is null ? "input" : ErrorKeyPrefix + field.Dto.Name, field is null ? "The input is not valid JSON for this job." : $"The value is not a valid {Describe(field.Dto)}.");
            return (null, Done(errors));
        }

        if (result is null)
        {
            Add("input", "The input must be a JSON object.");
            return (null, Done(errors));
        }

        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(result, new ValidationContext(result), results, validateAllProperties: true))
        {
            foreach (var failure in results)
            {
                var members = failure.MemberNames.ToList();
                var message = failure.ErrorMessage ?? "The value is not valid.";
                if (members.Count == 0)
                {
                    Add("input", message);
                }

                foreach (var member in members)
                {
                    var field = fields.FirstOrDefault(f => f.Property.Name == member);
                    Add(ErrorKeyPrefix + (field?.Dto.Name ?? JsonNamingPolicy.CamelCase.ConvertName(member)), message);
                }
            }

            return (null, Done(errors));
        }

        return (result, []);
    }

    private static Dictionary<string, string[]> Done(Dictionary<string, List<string>> errors) =>
        errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);

    private static string Describe(JobInputFieldDto field) => field.Format is null ? field.Type : $"{field.Type} ({field.Format})";

    /// <summary><c>$.olderThanDays</c> → <c>olderThanDays</c>; null for the root.</summary>
    private static string? FieldOfPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith("$.", StringComparison.Ordinal))
        {
            return null;
        }

        var name = path[2..];
        var end = name.IndexOfAny(['.', '[']);
        return end < 0 ? name : name[..end];
    }

    private static IReadOnlyList<Field> Fields(Type inputType) => Cache.GetOrAdd(inputType, Build);

    /// <summary>The public settable or constructor-bound properties, in declaration order.</summary>
    private static IReadOnlyList<Field> Build(Type inputType)
    {
        var parameters = inputType.GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault()?.GetParameters() ?? [];
        var nullability = new NullabilityInfoContext();
        var fields = new List<Field>();
        foreach (var property in inputType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.IsDefined(typeof(JsonIgnoreAttribute)))
            {
                continue;
            }

            var parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
            if (parameter is null && property.SetMethod?.IsPublic != true)
            {
                continue;
            }

            fields.Add(new Field(property, Describe(property, parameter, nullability)));
        }

        return fields;
    }

    private static JobInputFieldDto Describe(PropertyInfo property, ParameterInfo? parameter, NullabilityInfoContext nullability)
    {
        var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var isNullable = Nullable.GetUnderlyingType(property.PropertyType) is not null
            || (!property.PropertyType.IsValueType && nullability.Create(property).ReadState == NullabilityState.Nullable);
        var hasDefault = parameter is null || parameter.HasDefaultValue;
        var required = property.IsDefined(typeof(RequiredAttribute)) || (!hasDefault && !isNullable);

        JsonElement? defaultValue = null;
        if (parameter is { HasDefaultValue: true, DefaultValue: { } value })
        {
            defaultValue = JsonSerializer.SerializeToElement(type.IsEnum ? Enum.ToObject(type, value) : value, type, JobInput.SerializerOptions);
        }

        var range = property.GetCustomAttribute<RangeAttribute>();
        var (jsonType, format) = JsonTypeOf(type);
        int? minLength = property.GetCustomAttribute<MinLengthAttribute>()?.Length;
        int? maxLength = property.GetCustomAttribute<MaxLengthAttribute>()?.Length;
        if (property.GetCustomAttribute<StringLengthAttribute>() is { } length)
        {
            maxLength = length.MaximumLength;
            minLength = length.MinimumLength > 0 ? length.MinimumLength : minLength;
        }

        return new JobInputFieldDto(
            name,
            jsonType,
            format,
            required,
            isNullable,
            defaultValue,
            Number(range?.Minimum),
            Number(range?.Maximum),
            minLength,
            maxLength,
            type.IsEnum ? Enum.GetNames(type) : null);
    }

    private static (string Type, string? Format) JsonTypeOf(Type type)
    {
        if (type.IsEnum || type == typeof(string) || type == typeof(char))
        {
            return ("string", null);
        }

        return Type.GetTypeCode(type) switch
        {
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32
                or TypeCode.Int64 or TypeCode.UInt64 => ("integer", null),
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal => ("number", null),
            TypeCode.Boolean => ("boolean", null),
            TypeCode.DateTime => ("string", "date-time"),
            _ when type == typeof(DateTimeOffset) => ("string", "date-time"),
            _ when type == typeof(DateOnly) => ("string", "date"),
            _ when type == typeof(TimeSpan) => ("string", "duration"),
            _ when type == typeof(Guid) => ("string", "uuid"),
            _ when type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type) => ("array", null),
            _ => ("object", null),
        };
    }

    private static double? Number(object? value) => value switch
    {
        null => null,
        IConvertible convertible when value is not string => convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture),
        string text when double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
        _ => null,
    };

    private sealed record Field(PropertyInfo Property, JobInputFieldDto Dto);
}
