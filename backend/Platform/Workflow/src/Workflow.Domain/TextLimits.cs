namespace Workflow.Domain;

/// <summary>
/// How long the stored texts may be. A text a caller gives (a comment, a reason, a code) that is longer than its
/// column is refused before anything is written; a text the service itself makes (a rendered title, the words of a
/// failure) is cut to fit, because nobody could send a shorter one.
/// </summary>
public static class TextLimits
{
    /// <summary>A free text: a comment, a reason, a title, the words of a failure.</summary>
    public const int Text = 2000;

    /// <summary>A key: of a definition, a job type, a request.</summary>
    public const int Key = 200;

    /// <summary>A code: a step, a scope, a client, a group, an outcome.</summary>
    public const int Code = 100;

    /// <summary>The text itself when it fits, otherwise its beginning with a mark that it was cut.</summary>
    public static string Cut(string text, int limit = Text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= limit ? text : string.Concat(text.AsSpan(0, limit - 1), "…");
    }

    /// <summary><see cref="Cut(string, int)"/> for a text that may be absent.</summary>
    public static string? CutOrNull(string? text, int limit = Text) => text is null ? null : Cut(text, limit);
}
