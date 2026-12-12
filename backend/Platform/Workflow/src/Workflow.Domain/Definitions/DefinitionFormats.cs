using System.Diagnostics.CodeAnalysis;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions;

/// <summary>
/// The grammars of the texts a definition is made of (docs/plans/WORKFLOW-PLAN.md §§3.0–3.3): each as the regular expression
/// the plan gives, for the published schema, and as a test that never throws. The parser applies them; so can anything
/// that meets the same text elsewhere (a scope in a command, a setting key in the settings API).
/// </summary>
public static class DefinitionFormats
{
    /// <summary>A code: of a step, a queue, a transition, a decision, a reason, a reason list, a branch, a group.</summary>
    public const string CodePattern = "^[A-Z][A-Z0-9_]{0,59}$";

    /// <summary>A variable key; also a payload field, a form field key and an output.</summary>
    public const string VariableKeyPattern = "^[a-z][A-Za-z0-9]{0,39}$";

    public const string MessageNamePattern = "^[a-z][a-z0-9.-]{1,59}$";

    /// <summary>A definition key: <c>&lt;owner&gt;.&lt;name&gt;</c>.</summary>
    public const string DefinitionKeyPattern = @"^[a-z][a-z0-9-]{1,29}\.[a-z][a-z0-9-]{1,29}$";

    /// <summary>The code of a client system: a definition's <c>owner</c>, an entry of <c>access.clients</c>, the source of a group or of a manager relation.</summary>
    public const string ClientCodePattern = "^[a-z][a-z0-9-]{1,29}$";

    /// <summary>A scope of §3.0; the default scope <c>*</c> is written apart.</summary>
    public const string ScopePattern = "^[A-Z0-9][A-Z0-9_.-]{0,59}$";

    /// <summary>The scope that stands for every scope.</summary>
    public const string DefaultScope = "*";

    /// <summary>A platform permission code: <c>Module.Resource.Action</c>, as the Authorization service writes it.</summary>
    public const string PermissionCodePattern = @"^[A-Z][A-Za-z0-9]*\.[A-Z][A-Za-z0-9]*\.[A-Z][A-Za-z0-9]*$";

    public const int PermissionCodeMaxLength = 150;

    /// <summary>A group in an actor rule: a code, or a client code, a colon and a code.</summary>
    public const string GroupPattern = "^([a-z][a-z0-9-]{1,29}:)?[A-Z][A-Z0-9_]{0,59}$";

    /// <summary>A setting key: segments of <c>A-Z a-z 0-9 _ -</c> joined by dots, so that <c>{ "setting": k }</c> and <c>settings.k</c> name the same setting.</summary>
    public const string SettingKeyPattern = @"^[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*$";

    /// <summary>A user id: a GUID in <c>D</c> text (A10). Stored and compared in lower case; the schema accepts both cases.</summary>
    public const string UserIdPattern = "^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$";

    /// <summary>The longest setting key.</summary>
    public const int SettingKeyMaxLength = 120;

    /// <summary>
    /// The longest word a definition takes from a client system's own vocabulary: an outcome, an error code, a
    /// template, a signal type, a job type, a calendar code, a manager relation, a key of a job input or of a signal payload.
    /// </summary>
    public const int WordMaxLength = 120;

    /// <summary>The longest text shown to people: one language of a name, of a title or of a label.</summary>
    public const int DisplayTextMaxLength = 200;

    public static bool IsCode([NotNullWhen(true)] string? text) =>
        text is { Length: >= 1 and <= 60 } && IsUpper(text[0]) && Rest(text, 1, c => IsUpper(c) || char.IsAsciiDigit(c) || c == '_');

    public static bool IsVariableKey([NotNullWhen(true)] string? text) =>
        text is { Length: >= 1 and <= 40 } && IsLower(text[0]) && Rest(text, 1, char.IsAsciiLetterOrDigit);

    public static bool IsMessageName([NotNullWhen(true)] string? text) =>
        text is { Length: >= 2 and <= 60 } && IsLower(text[0]) && Rest(text, 1, c => IsLower(c) || char.IsAsciiDigit(c) || c is '.' or '-');

    public static bool IsDefinitionKey([NotNullWhen(true)] string? text)
    {
        if (text is null)
        {
            return false;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && IsClientCode(text[..dot]) && IsClientCode(text[(dot + 1)..]);
    }

    public static bool IsClientCode([NotNullWhen(true)] string? text) =>
        text is { Length: >= 2 and <= 30 } && IsLower(text[0]) && Rest(text, 1, c => IsLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>True for <c>*</c> and for a scope code.</summary>
    public static bool IsScope([NotNullWhen(true)] string? text) =>
        text == DefaultScope
        || (text is { Length: >= 1 and <= 60 }
            && (IsUpper(text[0]) || char.IsAsciiDigit(text[0]))
            && Rest(text, 1, c => IsUpper(c) || char.IsAsciiDigit(c) || c is '_' or '.' or '-'));

    public static bool IsPermissionCode([NotNullWhen(true)] string? text)
    {
        if (text is not { Length: >= 5 and <= PermissionCodeMaxLength })
        {
            return false;
        }

        var parts = text.Split('.');
        return parts.Length == 3 && parts.All(part => part.Length > 0 && IsUpper(part[0]) && Rest(part, 1, char.IsAsciiLetterOrDigit));
    }

    /// <summary>True for a setting key: at most <see cref="SettingKeyMaxLength"/> characters of <see cref="SettingKeyPattern"/>.</summary>
    public static bool IsSettingKey([NotNullWhen(true)] string? text) =>
        text is { Length: >= 1 and <= SettingKeyMaxLength } && text.Split('.').All(FieldPath.IsSegment);

    /// <summary>
    /// True for a word of a client system's own vocabulary (an outcome, a template, a job type …): 1 to
    /// <see cref="WordMaxLength"/> characters, no control character, no white space at either end. The plan gives these
    /// words no grammar; this is the least that lets them be stored and compared.
    /// </summary>
    public static bool IsWord([NotNullWhen(true)] string? text) =>
        text is { Length: >= 1 and <= WordMaxLength }
        && !char.IsWhiteSpace(text[0])
        && !char.IsWhiteSpace(text[^1])
        && Rest(text, 0, c => !char.IsControl(c));

    /// <summary>
    /// True for a text shown to people (one language of a name, of a title or of a label): not blank, at most
    /// <see cref="DisplayTextMaxLength"/> characters, no control character.
    /// </summary>
    public static bool IsDisplayText([NotNullWhen(true)] string? text) =>
        text is { Length: >= 1 and <= DisplayTextMaxLength } && !string.IsNullOrWhiteSpace(text) && Rest(text, 0, c => !char.IsControl(c));

    /// <summary>
    /// The user id as the platform stores and compares it: lower-case <c>D</c> text. False when <paramref name="text"/>
    /// is not a GUID written with its four hyphens.
    /// </summary>
    public static bool TryNormalizeUserId(string? text, [NotNullWhen(true)] out string? subject)
    {
        if (text is { Length: 36 } && Guid.TryParseExact(text, "D", out var id))
        {
            subject = id.ToString("D");
            return true;
        }

        subject = null;
        return false;
    }

    /// <summary>
    /// True when <paramref name="text"/> belongs to <paramref name="owner"/>: it starts with <c>&lt;owner&gt;.</c> — the
    /// rule of a definition key and of a job type (§3.1).
    /// </summary>
    public static bool BelongsTo(string? text, string owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return text is not null && text.Length > owner.Length + 1 && text.StartsWith(owner, StringComparison.Ordinal) && text[owner.Length] == '.';
    }

    private static bool IsUpper(char c) => c is >= 'A' and <= 'Z';

    private static bool IsLower(char c) => c is >= 'a' and <= 'z';

    private static bool Rest(string text, int from, Func<char, bool> allowed)
    {
        for (var i = from; i < text.Length; i++)
        {
            if (!allowed(text[i]))
            {
                return false;
            }
        }

        return true;
    }
}
