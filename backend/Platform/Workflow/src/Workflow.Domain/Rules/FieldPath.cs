using System.Diagnostics.CodeAnalysis;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;

namespace Workflow.Domain.Rules;

/// <summary>
/// The first word of a field reference (docs/plans/WORKFLOW-PLAN.md §3.3). <see cref="Vars"/> is the case's declared data;
/// the other nine are the reserved roots of §3.1, which a form or an effect never writes.
/// </summary>
public enum FieldRoot
{
    Vars,
    Case,
    Actor,
    Now,
    Settings,
    Message,
    Job,
    Branches,
    Calls,
    Step,
}

/// <summary>
/// A parsed field reference such as <c>vars.amount</c>, <c>branches.FINANCE.outcome</c> or <c>now</c>: a root and the
/// segments after it. Syntax only: which fields exist and where a root may be read is decided by the validator (WF011).
/// <c>now</c> stands alone; every other root is followed by at least one segment; a segment is one or more of
/// <c>A-Z a-z 0-9 _ -</c>.
/// </summary>
public sealed record FieldPath
{
    /// <summary>The same grammar as a regular expression, for the published schema.</summary>
    public const string Pattern = @"^(now|(vars|case|actor|settings|message|job|branches|calls|step)(\.[A-Za-z0-9_-]+)+)$";

    private FieldPath(FieldRoot root, ValueList<string> segments)
    {
        Root = root;
        Segments = segments;
    }

    public FieldRoot Root { get; }

    /// <summary>What follows the root, in order: <c>["FINANCE", "outcome"]</c> for <c>branches.FINANCE.outcome</c>.</summary>
    public ValueList<string> Segments { get; }

    /// <summary>The first segment, or null for <c>now</c>.</summary>
    public string? First => Segments.Count > 0 ? Segments[0] : null;

    /// <summary>The segments joined by dots: the key of <c>settings.&lt;key&gt;</c>; empty for <c>now</c>.</summary>
    public string Tail => string.Join('.', Segments);

    /// <summary>True for every root but <see cref="FieldRoot.Vars"/>: the roots of §3.1 that nothing in a definition writes.</summary>
    public bool IsReserved => Root != FieldRoot.Vars;

    /// <summary>Reads a reference. Never throws: false for null, for an unknown root and for a malformed segment.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out FieldPath? path)
    {
        path = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        var rootWord = dot < 0 ? text : text[..dot];
        if (!DefinitionVocabulary.TryRead<FieldRoot>(rootWord, out var root))
        {
            return false;
        }

        if (dot < 0)
        {
            if (root != FieldRoot.Now)
            {
                return false;
            }

            path = new FieldPath(root, ValueList<string>.Empty);
            return true;
        }

        if (root == FieldRoot.Now)
        {
            return false;
        }

        var segments = text[(dot + 1)..].Split('.');
        if (!segments.All(IsSegment))
        {
            return false;
        }

        path = new FieldPath(root, ValueList.Create<string>(segments));
        return true;
    }

    /// <summary>The reference <paramref name="text"/>; a <see cref="FormatException"/> when <see cref="TryParse"/> refuses it.</summary>
    public static FieldPath Parse(string text) =>
        TryParse(text, out var path) ? path : throw new FormatException($"'{text}' is not a field reference.");

    /// <summary>The reference made of <paramref name="root"/> and <paramref name="segments"/>; an <see cref="ArgumentException"/> when they do not form one.</summary>
    public static FieldPath Of(FieldRoot root, params string[] segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var valid = Enum.IsDefined(root) && segments.All(IsSegment) && (root == FieldRoot.Now ? segments.Length == 0 : segments.Length > 0);
        return valid
            ? new FieldPath(root, ValueList.Create<string>(segments))
            : throw new ArgumentException("The root and the segments do not form a field reference.", nameof(segments));
    }

    /// <summary>True for one well-formed segment: one or more of <c>A-Z a-z 0-9 _ -</c>.</summary>
    public static bool IsSegment([NotNullWhen(true)] string? text) =>
        !string.IsNullOrEmpty(text) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>The reference as it is written: <c>vars.amount</c>.</summary>
    public override string ToString()
    {
        var root = DefinitionVocabulary.WordOf(Root);
        return Segments.Count == 0 ? root : root + "." + Tail;
    }
}
