using System.Text.Json;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Rules;
using Codes = Workflow.Domain.Definitions.Validation.ValidationCodes;
using V = Workflow.Domain.Definitions.DefinitionVocabulary;

namespace Workflow.Domain.Definitions;

/// <summary>
/// Reads one parsed JSON document into the model and collects what it finds wrong. It never throws: every method
/// answers null (or a part with a hole in it) after it has reported a finding, and <see cref="DefinitionParser"/> gives
/// the model away only when there is no finding at all. This file holds the tools; the other parts hold one method for
/// each object of the language.
/// </summary>
internal sealed partial class DefinitionReader
{
    private readonly List<ValidationFinding> _findings = [];

    public IReadOnlyList<ValidationFinding> Findings => _findings;

    public bool HasFindings => _findings.Count > 0;

    /// <summary>True when the list of findings is full: the loops stop, because nothing read from here on is given away.</summary>
    public bool IsFull => _findings.Count >= DefinitionParser.MaxFindings;

    private static string Quote(string text) => "'" + DefinitionPath.Clip(text, DefinitionPath.MaxNameLength) + "'";

    private void Report(string code, DefinitionPath path, string message)
    {
        if (!IsFull)
        {
            _findings.Add(ValidationFinding.Error(code, path, message));
        }
    }

    private void Missing(string code, DefinitionPath path) => Report(code, path, "The property is required.");

    private void WrongKind(string code, DefinitionPath path, string expected, JsonElement found) =>
        Report(code, path, $"Expected {expected}, found {JsonText.KindName(found.ValueKind)}.");

    /// <summary>The properties of an object, each read once: an unknown one and one written twice are findings.</summary>
    private Fields? ReadObject(JsonElement element, DefinitionPath path, ObjectVocabulary vocabulary, string code = Codes.WF001)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            WrongKind(code, path, "an object", element);
            return null;
        }

        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (IsFull)
            {
                break;
            }

            if (!JsonText.TryGetName(property, out var name))
            {
                Report(code, path, "A property name holds a broken escape sequence.");
            }
            else if (!vocabulary.Has(name))
            {
                Report(code, path.Property(name), "The property is not known here.");
            }
            else if (!values.TryAdd(name, property.Value))
            {
                Report(code, path.Property(name), "The property is written twice.");
            }
        }

        return new Fields(path, values);
    }

    /// <summary>The entries of an object whose keys are free, in the sequence they are written: a key written twice is a finding.</summary>
    private List<Entry>? ReadMap(JsonElement element, DefinitionPath path, string code = Codes.WF001)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            WrongKind(code, path, "an object", element);
            return null;
        }

        var entries = new List<Entry>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (IsFull)
            {
                break;
            }

            if (!JsonText.TryGetName(property, out var key))
            {
                Report(code, path, "A key holds a broken escape sequence.");
            }
            else if (!keys.Add(key))
            {
                Report(code, path.Property(key), "The key is written twice.");
            }
            else
            {
                entries.Add(new Entry(key, property.Value, path.Property(key)));
            }
        }

        return entries;
    }

    /// <summary>A map from keys of <paramref name="keyFormat"/> to whatever <paramref name="read"/> reads.</summary>
    private OrderedMap<T>? ReadMapOf<T>(
        JsonElement element,
        DefinitionPath path,
        TextFormat keyFormat,
        Func<JsonElement, DefinitionPath, T?> read,
        string code = Codes.WF001)
        where T : class
    {
        var entries = ReadMap(element, path, code);
        if (entries is null)
        {
            return null;
        }

        var values = new List<KeyValuePair<string, T>>(entries.Count);
        foreach (var entry in entries)
        {
            if (!keyFormat.Accepts(entry.Key))
            {
                Report(code, entry.Path, $"The key {Quote(entry.Key)} is not {keyFormat.Described}.");
            }

            if (read(entry.Value, entry.Path) is { } value)
            {
                values.Add(new KeyValuePair<string, T>(entry.Key, value));
            }
        }

        return values.ToOrderedMap();
    }

    private ValueList<T>? ReadList<T>(JsonElement element, DefinitionPath path, Func<JsonElement, DefinitionPath, T?> read, string code = Codes.WF001)
        where T : class
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            WrongKind(code, path, "an array", element);
            return null;
        }

        var items = new List<T>(element.GetArrayLength());
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (IsFull)
            {
                break;
            }

            if (read(item, path.Index(index++)) is { } value)
            {
                items.Add(value);
            }
        }

        return items.ToValueList();
    }

    /// <summary>A list of texts of one format. A text of another format is reported with <paramref name="formatCode"/>.</summary>
    private ValueList<string>? ReadTexts(JsonElement element, DefinitionPath path, TextFormat format, string formatCode = Codes.WF001) =>
        ReadList(element, path, (item, itemPath) => ReadText(item, itemPath, format, Codes.WF001, formatCode));

    private string? ReadText(JsonElement element, DefinitionPath path, string code = Codes.WF001)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            WrongKind(code, path, "a string", element);
            return null;
        }

        if (!JsonText.TryGetText(element, out var text))
        {
            Report(code, path, "The text holds a broken escape sequence.");
            return null;
        }

        return text;
    }

    private string? ReadText(JsonElement element, DefinitionPath path, TextFormat format, string code = Codes.WF001) =>
        ReadText(element, path, format, code, code);

    private string? ReadText(JsonElement element, DefinitionPath path, TextFormat format, string code, string formatCode)
    {
        var text = ReadText(element, path, code);
        if (text is null)
        {
            return null;
        }

        if (!format.Accepts(text))
        {
            Report(formatCode, path, $"{Quote(text)} is not {format.Described}.");
            return null;
        }

        return text;
    }

    private bool? ReadBoolean(JsonElement element, DefinitionPath path, string code = Codes.WF001)
    {
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return element.ValueKind == JsonValueKind.True;
        }

        WrongKind(code, path, "a boolean", element);
        return null;
    }

    private decimal? ReadNumber(JsonElement element, DefinitionPath path, string code = Codes.WF001)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            WrongKind(code, path, "a number", element);
            return null;
        }

        if (!element.TryGetDecimal(out var number))
        {
            Report(code, path, "The number is outside the range this service holds.");
            return null;
        }

        return number;
    }

    /// <summary>A whole number, however it is spelled: 3, 3.0 and 3e0 are the same.</summary>
    private int? ReadInteger(JsonElement element, DefinitionPath path, string code = Codes.WF001)
    {
        if (ReadNumber(element, path, code) is not { } number)
        {
            return null;
        }

        if (number != decimal.Truncate(number) || number < int.MinValue || number > int.MaxValue)
        {
            Report(code, path, "Expected a whole number.");
            return null;
        }

        return (int)number;
    }

    private TEnum? ReadWord<TEnum>(JsonElement element, DefinitionPath path, string code = Codes.WF001)
        where TEnum : struct, Enum
    {
        var text = ReadText(element, path, code);
        if (text is null)
        {
            return null;
        }

        if (V.TryRead<TEnum>(text, out var value))
        {
            return value;
        }

        Report(code, path, $"{Quote(text)} is not one of: {string.Join(", ", V.Words<TEnum>().Words)}.");
        return null;
    }

    private FieldPath? ReadFieldPath(JsonElement element, DefinitionPath path)
    {
        var text = ReadText(element, path, Codes.WF011);
        if (text is null)
        {
            return null;
        }

        if (!FieldPath.TryParse(text, out var field))
        {
            Report(Codes.WF011, path, $"{Quote(text)} is not a field reference: a root (vars, case, actor, settings, message, job, branches, calls, step) and dot-separated segments, or now.");
            return null;
        }

        return field;
    }

    // A property of an object: the value when it is written, null when it is not. "Required" reports the absence.

    private T? Optional<T>(Fields fields, string name, Func<JsonElement, DefinitionPath, T?> read)
        where T : class =>
        fields.TryGet(name, out var element) ? read(element, fields.Path.Property(name)) : null;

    private T? Required<T>(Fields fields, string name, Func<JsonElement, DefinitionPath, T?> read, string code = Codes.WF001)
        where T : class
    {
        if (fields.TryGet(name, out var element))
        {
            return read(element, fields.Path.Property(name));
        }

        Missing(code, fields.Path.Property(name));
        return null;
    }

    private string? OptionalText(Fields fields, string name, TextFormat format, string code = Codes.WF001) =>
        fields.TryGet(name, out var element) ? ReadText(element, fields.Path.Property(name), format, code) : null;

    private string? RequiredText(Fields fields, string name, TextFormat format, string code = Codes.WF001)
    {
        if (fields.TryGet(name, out var element))
        {
            return ReadText(element, fields.Path.Property(name), format, code);
        }

        Missing(code, fields.Path.Property(name));
        return null;
    }

    private bool? OptionalBoolean(Fields fields, string name, string code = Codes.WF001) =>
        fields.TryGet(name, out var element) ? ReadBoolean(element, fields.Path.Property(name), code) : null;

    private decimal? OptionalNumber(Fields fields, string name, string code = Codes.WF001) =>
        fields.TryGet(name, out var element) ? ReadNumber(element, fields.Path.Property(name), code) : null;

    private int? OptionalInteger(Fields fields, string name, string code = Codes.WF001) =>
        fields.TryGet(name, out var element) ? ReadInteger(element, fields.Path.Property(name), code) : null;

    private int? RequiredInteger(Fields fields, string name, string code = Codes.WF001)
    {
        if (fields.TryGet(name, out var element))
        {
            return ReadInteger(element, fields.Path.Property(name), code);
        }

        Missing(code, fields.Path.Property(name));
        return null;
    }

    private TEnum? OptionalWord<TEnum>(Fields fields, string name, string code = Codes.WF001)
        where TEnum : struct, Enum =>
        fields.TryGet(name, out var element) ? ReadWord<TEnum>(element, fields.Path.Property(name), code) : null;

    private TEnum? RequiredWord<TEnum>(Fields fields, string name, string code = Codes.WF001)
        where TEnum : struct, Enum
    {
        if (fields.TryGet(name, out var element))
        {
            return ReadWord<TEnum>(element, fields.Path.Property(name), code);
        }

        Missing(code, fields.Path.Property(name));
        return null;
    }

    /// <summary>A grammar of a text and the words a finding describes it with.</summary>
    private sealed record TextFormat(Func<string?, bool> Accepts, string Described)
    {
        public static readonly TextFormat Code = new(DefinitionFormats.IsCode, "a code: a capital letter, then at most 59 of A-Z, 0-9 and _");
        public static readonly TextFormat VariableKey = new(DefinitionFormats.IsVariableKey, "a variable key: a small letter, then at most 39 letters and digits");
        public static readonly TextFormat MessageName = new(DefinitionFormats.IsMessageName, "a message name: a small letter, then 1 to 59 of a-z, 0-9, dot and hyphen");
        public static readonly TextFormat DefinitionKey = new(DefinitionFormats.IsDefinitionKey, "a definition key: <owner>.<name>, each a small letter, then 1 to 29 of a-z, 0-9 and hyphen");
        public static readonly TextFormat ClientCode = new(DefinitionFormats.IsClientCode, "the code of a client system: a small letter, then 1 to 29 of a-z, 0-9 and hyphen");
        public static readonly TextFormat SettingKey = new(DefinitionFormats.IsSettingKey, "a setting key: at most 120 characters of A-Z, a-z, 0-9, _ and hyphen in segments joined by dots");
        public static readonly TextFormat Segment = new(FieldPath.IsSegment, "a key a field reference can name: one or more of A-Z, a-z, 0-9, _ and hyphen");
        public static readonly TextFormat Word = new(DefinitionFormats.IsWord, "a word of 1 to 120 characters with no control character and no space at either end");
        public static readonly TextFormat DisplayText = new(DefinitionFormats.IsDisplayText, "a text of 1 to 200 characters that is not blank and holds no control character");
    }

    /// <summary>One entry of a map: its key, its value and its place.</summary>
    private readonly record struct Entry(string Key, JsonElement Value, DefinitionPath Path);

    /// <summary>The known properties of one object, by name, and the place of the object.</summary>
    private sealed class Fields(DefinitionPath path, Dictionary<string, JsonElement> values)
    {
        public DefinitionPath Path { get; } = path;

        public bool Has(string name) => values.ContainsKey(name);

        public bool TryGet(string name, out JsonElement value) => values.TryGetValue(name, out value);
    }
}
