using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Workflow.Domain.Data;

/// <summary>How this service reads and writes JSON text: strict on the way in, one spelling on the way out.</summary>
internal static class JsonText
{
    /// <summary>The deepest nesting a text may have.</summary>
    public const int MaxDepth = 64;

    /// <summary>No comments, no trailing commas, at most <see cref="MaxDepth"/> levels: deeper text is refused, so no reader recurses further.</summary>
    public static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = MaxDepth,
    };

    /// <summary>The text <paramref name="write"/> produces. Arabic is written as it is, and a line ends with a line feed on every machine.</summary>
    public static string Write(Action<Utf8JsonWriter> write, bool indented)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var options = new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = indented,
            NewLine = "\n",
        };
        using (var writer = new Utf8JsonWriter(buffer, options))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The one spelling of a number: no exponent, no trailing zero, no negative zero (100000, 0.5, -12.25).</summary>
    public static string Canonical(decimal value) =>
        value == 0m ? "0" : value.ToString("0.#############################", CultureInfo.InvariantCulture);

    public static void WriteNumber(Utf8JsonWriter writer, decimal value) => writer.WriteRawValue(Canonical(value), skipInputValidation: true);

    /// <summary>False for a string or a property name with a broken escape sequence (a lone surrogate), which the framework refuses to decode.</summary>
    public static bool TryGetText(JsonElement element, out string text)
    {
        try
        {
            text = element.GetString() ?? string.Empty;
            return true;
        }
        catch (InvalidOperationException)
        {
            text = string.Empty;
            return false;
        }
    }

    /// <summary>The name of a property; false when it cannot be decoded.</summary>
    public static bool TryGetName(JsonProperty property, out string name)
    {
        try
        {
            name = property.Name;
            return true;
        }
        catch (InvalidOperationException)
        {
            name = string.Empty;
            return false;
        }
    }

    /// <summary>The word a message uses for a JSON value kind.</summary>
    public static string KindName(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        _ => "nothing",
    };
}
