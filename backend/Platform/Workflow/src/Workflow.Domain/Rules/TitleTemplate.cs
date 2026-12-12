using System.Diagnostics.CodeAnalysis;
using Workflow.Domain.Data;

namespace Workflow.Domain.Rules;

/// <summary>
/// One language of a title (<c>caseTitle</c>, a task's <c>title</c>) cut into its parts: plain text and placeholders
/// such as <c>{vars.reference}</c>. A placeholder is a field reference between braces; a brace is never plain text.
/// Syntax only: which fields a title may name is WF010, and rendering is the engine's work.
/// </summary>
public sealed record TitleTemplate
{
    private TitleTemplate(ValueList<TitlePart> parts) => Parts = parts;

    /// <summary>The parts in the order they are written. An empty text has none.</summary>
    public ValueList<TitlePart> Parts { get; }

    /// <summary>The fields the title names, in the order they are written.</summary>
    public IEnumerable<FieldPath> Placeholders => Parts.OfType<TitlePlaceholder>().Select(part => part.Path);

    /// <summary>Reads a title. Never throws: false for null, for a brace that is not closed or not opened and for a placeholder that is not a field reference.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out TitleTemplate? template)
    {
        template = null;
        if (text is null)
        {
            return false;
        }

        var parts = new List<TitlePart>();
        var position = 0;
        while (position < text.Length)
        {
            var open = text.IndexOf('{', position);
            var plainEnd = open < 0 ? text.Length : open;
            if (text.AsSpan(position, plainEnd - position).Contains('}'))
            {
                return false;
            }

            if (plainEnd > position)
            {
                parts.Add(new TitleText(text[position..plainEnd]));
            }

            if (open < 0)
            {
                break;
            }

            var close = text.IndexOf('}', open + 1);
            if (close < 0 || !FieldPath.TryParse(text[(open + 1)..close], out var path))
            {
                return false;
            }

            parts.Add(new TitlePlaceholder(path));
            position = close + 1;
        }

        template = new TitleTemplate(parts.ToValueList());
        return true;
    }

    /// <summary>The title as it is written.</summary>
    public override string ToString() => string.Concat(Parts.Select(part => part is TitlePlaceholder placeholder ? "{" + placeholder.Path + "}" : ((TitleText)part).Text));
}

/// <summary>One part of a title: <see cref="TitleText"/> or <see cref="TitlePlaceholder"/>.</summary>
public abstract record TitlePart
{
    private protected TitlePart()
    {
    }
}

/// <summary>Plain text.</summary>
public sealed record TitleText(string Text) : TitlePart;

/// <summary><c>{vars.reference}</c>: the value of a field when the title is rendered.</summary>
public sealed record TitlePlaceholder(FieldPath Path) : TitlePart;
