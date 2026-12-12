using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Workflow.Domain.Data;

namespace Workflow.Domain.Definitions;

/// <summary>The JSON spelling of one object type of a definition document: its name and its property names in canonical order.</summary>
public sealed record ObjectVocabulary(string Name, ValueList<string> Properties)
{
    public bool Has(string property) => PositionOf(property) >= 0;

    /// <summary>The place of <paramref name="property"/> in the canonical order, or -1 when the object has no such property.</summary>
    public int PositionOf(string property)
    {
        for (var i = 0; i < Properties.Count; i++)
        {
            if (string.Equals(Properties[i], property, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>The properties one variant of an object type carries beyond the common ones: those it must have and those it may have.</summary>
public sealed record VariantVocabulary(ValueList<string> Required, ValueList<string> Optional)
{
    public static VariantVocabulary None { get; } = new([], []);

    public bool Has(string property) =>
        Required.Contains(property, StringComparer.Ordinal) || Optional.Contains(property, StringComparer.Ordinal);
}

/// <summary>The JSON words of one closed word list: its name and its words in the plan's order.</summary>
public interface IEnumVocabulary
{
    /// <summary>The name of the enum type.</summary>
    string Name { get; }

    ValueList<string> Words { get; }
}

/// <summary>
/// The JSON words of the enum <typeparamref name="TEnum"/>. A word is the member's name with a lower-case first letter
/// (<c>ShortestQueue</c> is written <c>shortestQueue</c>): the code's names are the plan's words.
/// </summary>
public sealed class EnumVocabulary<TEnum> : IEnumVocabulary
    where TEnum : struct, Enum
{
    private readonly FrozenDictionary<TEnum, string> _words;
    private readonly FrozenDictionary<string, TEnum> _values;

    internal EnumVocabulary()
    {
        var members = Enum.GetValues<TEnum>();
        Name = typeof(TEnum).Name;
        Words = members.Select(WordFor).ToValueList();
        _words = members.ToFrozenDictionary(member => member, WordFor);
        _values = members.ToFrozenDictionary(WordFor, member => member, StringComparer.Ordinal);
    }

    public string Name { get; }

    public ValueList<string> Words { get; }

    /// <summary>The word of <paramref name="value"/>; an <see cref="ArgumentOutOfRangeException"/> for a number that is no member.</summary>
    public string WordOf(TEnum value) =>
        _words.TryGetValue(value, out var word) ? word : throw new ArgumentOutOfRangeException(nameof(value), value, $"Not a member of {Name}.");

    /// <summary>The member written <paramref name="word"/>. Words are case-sensitive.</summary>
    public bool TryRead([NotNullWhen(true)] string? word, out TEnum value)
    {
        if (word is not null && _values.TryGetValue(word, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string WordFor(TEnum member)
    {
        var name = member.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}
