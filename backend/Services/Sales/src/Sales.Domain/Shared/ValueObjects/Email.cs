using System.Text.RegularExpressions;
using BB.Domain;
using Sales.Domain.Errors;

namespace Sales.Domain.Shared.ValueObjects;

/// <summary>Shared value object: a normalized (trimmed, lower-case) e-mail address.</summary>
public sealed partial record Email
{
    public const int MaxLength = 254;

    private Email(string value) => Value = value;

    public string Value { get; }

    public static Result<Email> Create(string? value, string field = "Email")
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized.Length == 0)
        {
            return SalesErrorCodes.Customer.Email.Required.ToError(field);
        }

        if (normalized.Length > MaxLength || !Pattern().IsMatch(normalized))
        {
            return SalesErrorCodes.Customer.Email.Invalid.ToError(field);
        }

        return new Email(normalized);
    }

    /// <summary>Rebuilds an Email already validated before it was stored (used by persistence).</summary>
    public static Email FromStorage(string value) => new(value);

    public override string ToString() => Value;

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex Pattern();
}
