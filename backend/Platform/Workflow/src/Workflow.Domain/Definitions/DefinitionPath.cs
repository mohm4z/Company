using System.Globalization;

namespace Workflow.Domain.Definitions;

/// <summary>
/// The place of a finding in a definition document, written as a JSON path: <c>$.steps[3].task.sla</c>. The parser and
/// the validator build every path with this type, so that one place is always written one way.
/// <code>DefinitionPath.Root.Property("steps").Index(3).Property("task")   // $.steps[3].task</code>
/// A property that is missing is reported at the path it would have. A name that is not a plain identifier (a map key
/// such as <c>total-amount</c>, the <c>$</c> of a reference) is written in brackets: <c>$.steps[0].task.sla['$']</c>.
/// </summary>
public readonly record struct DefinitionPath
{
    /// <summary>A name longer than this is cut in a path, so that a hostile document cannot make a finding as large as itself.</summary>
    public const int MaxNameLength = 80;

    private readonly string? _text;

    private DefinitionPath(string text) => _text = text;

    /// <summary>The document itself: <c>$</c>.</summary>
    public static DefinitionPath Root => new("$");

    public static implicit operator string(DefinitionPath path) => path.ToString();

    /// <summary>The path of the property <paramref name="name"/> of this place.</summary>
    public DefinitionPath Property(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var shown = Clip(name, MaxNameLength);
        return new DefinitionPath(IsPlainName(shown)
            ? ToString() + "." + shown
            : ToString() + "['" + shown.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "']");
    }

    /// <summary>The path of the item at <paramref name="index"/> (from 0) of this list.</summary>
    public DefinitionPath Index(int index) => new(ToString() + "[" + index.ToString(CultureInfo.InvariantCulture) + "]");

    public override string ToString() => _text ?? "$";

    /// <summary><paramref name="text"/>, cut after <paramref name="max"/> characters and marked with an ellipsis when it is longer.</summary>
    internal static string Clip(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        // Never cut a surrogate pair in two: the half would not be valid text.
        var length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..length] + "…";
    }

    private static bool IsPlainName(string name)
    {
        if (name.Length == 0 || !(char.IsAsciiLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
