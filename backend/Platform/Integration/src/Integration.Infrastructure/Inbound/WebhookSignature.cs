using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Integration.Infrastructure.Inbound;

/// <summary>
/// The partner signature (docs/plans/INTEGRATION-PLAN.md D13, §9; PARTNER-GUIDE.md): <c>X-Partner-Signature: sha256=&lt;hex&gt;</c>,
/// the lower-case hex of <c>HMAC-SHA256(key = UTF-8 bytes of the secret, message = timestamp + "." + raw body)</c>, where
/// the timestamp is the <c>X-Partner-Timestamp</c> header as sent (Unix seconds).
/// </summary>
public static class WebhookSignature
{
    public const string Prefix = "sha256=";

    /// <summary>The header value a partner sends.</summary>
    public static string Compute(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(timestamp);
        return Prefix + Convert.ToHexStringLower(Mac(secret, timestamp, body));
    }

    /// <summary>
    /// True when <paramref name="signature"/> (with or without the <c>sha256=</c> prefix, hex in any case) is the MAC of
    /// the message. The comparison takes the same time wherever the first difference is.
    /// </summary>
    public static bool Verify(string secret, string timestamp, ReadOnlySpan<byte> body, string? signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        var hex = signature.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? signature[Prefix.Length..] : signature;
        if (hex.Length != 64)
        {
            return false;
        }

        byte[] given;
        try
        {
            given = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(given, Mac(secret, timestamp, body));
    }

    /// <summary>
    /// The bytes a query signs in place of a body (§9 "Query"): the UTF-8 of the method in upper case, the path and the
    /// query string exactly as sent, with nothing between them, e.g. <c>GET/partners/v1/queries/customer-status?taxNumber=300123456700003</c>.
    /// The signed message is then <c>timestamp + "." + that</c>, as for a webhook.
    /// </summary>
    public static byte[] QueryMessage(string method, string pathAndQuery)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        return Encoding.UTF8.GetBytes(method.ToUpperInvariant() + pathAndQuery);
    }

    /// <summary>The timestamp as Unix seconds, or null when it is not one.</summary>
    public static long? ParseTimestamp(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;

    private static byte[] Mac(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message);
    }
}
