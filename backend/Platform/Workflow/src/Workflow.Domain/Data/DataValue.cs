using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Workflow.Domain.Data;

/// <summary>The six shapes of a <see cref="DataValue"/>.</summary>
public enum DataKind
{
    Null,
    Boolean,
    Number,
    Text,
    List,
    Map,
}

/// <summary>
/// One immutable JSON-shaped value: null, a boolean, a number, a text, a list or a map. Two values are equal when they
/// have the same shape and content: 1 equals 1.0, and two maps with the same entries are equal in any order of keys.
/// It is every literal of a definition and the data a case holds. A C# null never is a value: it means "absent".
/// </summary>
public abstract record DataValue
{
    private protected DataValue()
    {
    }

    public abstract DataKind Kind { get; }

    /// <summary>The JSON null.</summary>
    public static DataValue Null => DataNull.Instance;

    public static DataValue True { get; } = new DataBoolean(true);

    public static DataValue False { get; } = new DataBoolean(false);

    public bool IsNull => Kind == DataKind.Null;

    public static implicit operator DataValue(bool value) => Of(value);

    public static implicit operator DataValue(int value) => Of(value);

    public static implicit operator DataValue(long value) => Of(value);

    public static implicit operator DataValue(decimal value) => Of(value);

    public static implicit operator DataValue(string value) => Of(value);

    public static DataValue Of(bool value) => value ? True : False;

    public static DataValue Of(decimal value) => new DataNumber(value);

    public static DataValue Of(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new DataText(value);
    }

    public static DataValue ListOf(params DataValue[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new DataList(ValueList.Create<DataValue>(items));
    }

    public static DataValue ListOf(IEnumerable<DataValue> items) => new DataList(items.ToValueList());

    public static DataValue MapOf(params (string Key, DataValue Value)[] entries) => new DataMap(OrderedMap.Of(entries));

    public static DataValue MapOf(IEnumerable<KeyValuePair<string, DataValue>> entries) => new DataMap(entries.ToOrderedMap());

    /// <summary>The boolean, or null when the value is of another kind.</summary>
    public bool? AsBoolean() => this is DataBoolean boolean ? boolean.Value : null;

    /// <summary>The number, or null when the value is of another kind.</summary>
    public decimal? AsNumber() => this is DataNumber number ? number.Value : null;

    /// <summary>The text, or null when the value is of another kind.</summary>
    public string? AsText() => this is DataText text ? text.Value : null;

    /// <summary>The items, or null when the value is of another kind.</summary>
    public ValueList<DataValue>? AsList() => this is DataList list ? list.Items : null;

    /// <summary>The entries, or null when the value is of another kind.</summary>
    public OrderedMap<DataValue>? AsMap() => this is DataMap map ? map.Entries : null;

    /// <summary>
    /// The value at the end of <paramref name="segments"/>, or null when the path leads nowhere. A segment names a key of
    /// a map, or — written in digits, from 0 — an item of a list. No segment gives this value.
    /// </summary>
    public DataValue? Find(params string[] segments) => Find((IEnumerable<string>)segments);

    /// <inheritdoc cref="Find(string[])"/>
    public DataValue? Find(IEnumerable<string> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var current = this;
        foreach (var segment in segments)
        {
            switch (current)
            {
                case DataMap map when segment is not null && map.Entries.TryGetValue(segment, out var entry):
                    current = entry;
                    break;
                case DataList list when TryReadPosition(segment, out var position) && position < list.Items.Count:
                    current = list.Items[position];
                    break;
                default:
                    return null;
            }
        }

        return current;
    }

    /// <summary>Reads a JSON text. False for text that is not JSON, for an object that writes a key twice and for a number a decimal cannot hold.</summary>
    public static bool TryParse(string? json, [NotNullWhen(true)] out DataValue? value) => TryParse(json, out value, out _);

    /// <summary>As <see cref="TryParse(string?, out DataValue?)"/>, with the reason of a refusal in English.</summary>
    public static bool TryParse(string? json, [NotNullWhen(true)] out DataValue? value, [NotNullWhen(false)] out string? error)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The text is empty.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonText.ReadOptions);
            return TryFromJson(document.RootElement, out value, out error);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            error = "The text is not valid JSON.";
            return false;
        }
    }

    /// <summary>The value of <paramref name="json"/>; a <see cref="FormatException"/> when <see cref="TryParse(string?, out DataValue?)"/> refuses it.</summary>
    public static DataValue Parse(string json) =>
        TryParse(json, out var value, out var error) ? value : throw new FormatException(error);

    /// <summary>Reads a parsed JSON element; refuses what <see cref="TryParse(string?, out DataValue?)"/> refuses.</summary>
    public static bool TryFromJson(JsonElement element, [NotNullWhen(true)] out DataValue? value, [NotNullWhen(false)] out string? error)
    {
        error = null;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                value = Null;
                return true;
            case JsonValueKind.True:
                value = True;
                return true;
            case JsonValueKind.False:
                value = False;
                return true;
            case JsonValueKind.Number:
                if (element.TryGetDecimal(out var number))
                {
                    value = new DataNumber(number);
                    return true;
                }

                value = null;
                error = "A number is outside the range a decimal holds.";
                return false;
            case JsonValueKind.String:
                if (JsonText.TryGetText(element, out var text))
                {
                    value = new DataText(text);
                    return true;
                }

                value = null;
                error = "A text holds a broken escape sequence.";
                return false;
            case JsonValueKind.Array:
                return TryReadList(element, out value, out error);
            case JsonValueKind.Object:
                return TryReadMap(element, out value, out error);
            default:
                value = null;
                error = "There is no value.";
                return false;
        }
    }

    /// <summary>The value as JSON text on one line: numbers in their one spelling, Arabic as it is.</summary>
    /// <param name="sortKeys">True writes the keys of every map in ordinal order; false keeps the order they were written in.</param>
    /// <param name="indented">True writes one property a line.</param>
    public string ToJson(bool sortKeys = false, bool indented = false) => JsonText.Write(writer => WriteTo(writer, sortKeys), indented);

    /// <summary>Writes the value to <paramref name="writer"/> as <see cref="ToJson"/> spells it.</summary>
    public void WriteTo(Utf8JsonWriter writer, bool sortKeys = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (this)
        {
            case DataBoolean boolean:
                writer.WriteBooleanValue(boolean.Value);
                break;
            case DataNumber number:
                JsonText.WriteNumber(writer, number.Value);
                break;
            case DataText text:
                writer.WriteStringValue(text.Value);
                break;
            case DataList list:
                writer.WriteStartArray();
                foreach (var item in list.Items)
                {
                    item.WriteTo(writer, sortKeys);
                }

                writer.WriteEndArray();
                break;
            case DataMap map:
                writer.WriteStartObject();
                foreach (var entry in sortKeys ? map.Entries.SortedByKey() : map.Entries)
                {
                    writer.WritePropertyName(entry.Key);
                    entry.Value.WriteTo(writer, sortKeys);
                }

                writer.WriteEndObject();
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    /// <summary>The JSON text of the value.</summary>
    public sealed override string ToString() => ToJson();

    private static bool TryReadList(JsonElement element, [NotNullWhen(true)] out DataValue? value, [NotNullWhen(false)] out string? error)
    {
        var items = new DataValue[element.GetArrayLength()];
        var count = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (!TryFromJson(item, out var read, out error))
            {
                value = null;
                return false;
            }

            items[count++] = read;
        }

        value = new DataList(ValueList.Create<DataValue>(items));
        error = null;
        return true;
    }

    private static bool TryReadMap(JsonElement element, [NotNullWhen(true)] out DataValue? value, [NotNullWhen(false)] out string? error)
    {
        var entries = new List<KeyValuePair<string, DataValue>>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            value = null;
            if (!JsonText.TryGetName(property, out var name))
            {
                error = "A key holds a broken escape sequence.";
                return false;
            }

            if (!keys.Add(name))
            {
                error = "An object writes a key twice.";
                return false;
            }

            if (!TryFromJson(property.Value, out var read, out error))
            {
                return false;
            }

            entries.Add(new KeyValuePair<string, DataValue>(name, read));
        }

        value = new DataMap(entries.ToOrderedMap());
        error = null;
        return true;
    }

    private static bool TryReadPosition(string? segment, out int position)
    {
        position = 0;
        return segment is { Length: > 0 and <= 9 }
            && (segment.Length == 1 || segment[0] != '0')
            && segment.All(char.IsAsciiDigit)
            && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out position);
    }
}

/// <summary>The JSON null.</summary>
public sealed record DataNull : DataValue
{
    private DataNull()
    {
    }

    public static DataNull Instance { get; } = new();

    public override DataKind Kind => DataKind.Null;
}

/// <summary>True or false.</summary>
public sealed record DataBoolean(bool Value) : DataValue
{
    public override DataKind Kind => DataKind.Boolean;
}

/// <summary>A number. 100000, 100000.0 and 1e5 are the same number.</summary>
public sealed record DataNumber(decimal Value) : DataValue
{
    public override DataKind Kind => DataKind.Number;

    /// <summary>The one spelling of the number: no exponent, no trailing zero (100000, 0.5, -12.25).</summary>
    public string ToCanonicalText() => JsonText.Canonical(Value);
}

/// <summary>A text.</summary>
public sealed record DataText(string Value) : DataValue
{
    public override DataKind Kind => DataKind.Text;
}

/// <summary>A list of values, in order.</summary>
public sealed record DataList(ValueList<DataValue> Items) : DataValue
{
    public override DataKind Kind => DataKind.List;
}

/// <summary>A map of values by key.</summary>
public sealed record DataMap(OrderedMap<DataValue> Entries) : DataValue
{
    public override DataKind Kind => DataKind.Map;
}
