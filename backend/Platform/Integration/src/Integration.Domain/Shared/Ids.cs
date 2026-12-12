using System.Text.RegularExpressions;

namespace Integration.Domain.Shared;

/// <summary>
/// Text ids chosen by people or code (connection, connector, capability, partner, operation): lower case letters,
/// digits, hyphens and dots, starting with a letter, at most 100 characters. Stable: other rows and services point to them.
/// </summary>
public static partial class Ids
{
    public const int MaxLength = 100;

    public static bool IsValid(string? id) => id is { Length: > 0 and <= MaxLength } && Pattern().IsMatch(id);

    [GeneratedRegex("^[a-z][a-z0-9.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
