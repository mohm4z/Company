using System.Security.Cryptography;

namespace BB.Observability.Errors;

/// <summary>
/// The short reference of one error (docs/plans/LOGGING-PLAN.md §6): 8 random characters (40 bits) in Crockford base32
/// (<c>0-9</c>, <c>A-Z</c> without <c>I</c>, <c>L</c>, <c>O</c>, <c>U</c>), written <c>XXXX-XXXX</c> (<c>7K3Q-9XMA</c>).
/// Logged in <c>error.id</c> exactly as shown, returned as <c>errorId</c> in the problem details and shown to the user.
/// Always made by the server.
/// </summary>
public readonly record struct ErrorId
{
    internal const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private readonly string? _value;

    private ErrorId(string value) => _value = value;

    /// <summary><c>XXXX-XXXX</c>.</summary>
    public string Value => _value ?? throw new InvalidOperationException("Use ErrorId.New() to create an error id.");

    public static ErrorId New()
    {
        Span<byte> random = stackalloc byte[5];
        RandomNumberGenerator.Fill(random);
        ulong bits = 0;
        foreach (var b in random)
        {
            bits = (bits << 8) | b;
        }

        Span<char> chars = stackalloc char[9];
        for (var i = 7; i >= 0; i--)
        {
            chars[i < 4 ? i : i + 1] = Alphabet[(int)(bits & 0x1F)];
            bits >>= 5;
        }

        chars[4] = '-';
        return new ErrorId(new string(chars));
    }

    /// <summary>True for <c>XXXX-XXXX</c> with Crockford base32 characters (upper case, as created).</summary>
    public static bool IsValid(string? value) =>
        value is { Length: 9 } && value[4] == '-' && value.Where((c, i) => i != 4).All(c => Alphabet.Contains(c, StringComparison.Ordinal));

    public override string ToString() => Value;
}
