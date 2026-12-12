using BB.Domain;
using Integration.Domain.Connections;

namespace Integration.Domain.Secrets;

/// <summary>
/// One secret of a connection (<c>INT_SECRETS</c>, key: connection id + name), encrypted at rest and write-only: no read
/// API returns it, and only the connector context decrypts it (docs/plans/INTEGRATION-PLAN.md D16, §10). Audited without the
/// value ("secret ApiKey replaced").
/// </summary>
public sealed class ConnectionSecret
{
    public const int NameMaxLength = 100;

    private ConnectionSecret(string connectionId, string name, EncryptedValue value, DateTime nowUtc, string updatedBy)
    {
        ConnectionId = connectionId;
        Name = name;
        CipherText = value.CipherText;
        Nonce = value.Nonce;
        KeyId = value.KeyId;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = updatedBy;
    }

    public string ConnectionId { get; private init; }

    public string Name { get; private init; }

    public byte[] CipherText { get; private set; }

    public byte[] Nonce { get; private set; }

    /// <summary>Id of the master key that encrypted it (<c>Integration:Secrets:Keys</c>).</summary>
    public string KeyId { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public string UpdatedBy { get; private set; }

    public EncryptedValue Value => new(CipherText, Nonce, KeyId);

    public static ConnectionSecret Create(string connectionId, string name, EncryptedValue value, DateTime nowUtc, string updatedBy)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new ConnectionSecret(connectionId, name, value, nowUtc, updatedBy);
    }

    /// <summary>A new value from a person.</summary>
    public void Replace(EncryptedValue value, DateTime nowUtc, string updatedBy)
    {
        ArgumentNullException.ThrowIfNull(value);
        (CipherText, Nonce, KeyId) = (value.CipherText, value.Nonce, value.KeyId);
        UpdatedAtUtc = nowUtc;
        UpdatedBy = updatedBy;
    }

    /// <summary>The same value under another master key (key rotation); who and when stay as they were.</summary>
    public void ReEncrypt(EncryptedValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        (CipherText, Nonce, KeyId) = (value.CipherText, value.Nonce, value.KeyId);
    }

    public static Result<string> ValidateName(string? name, IReadOnlyList<string> allowedNames) =>
        name is not null && allowedNames.Contains(name, StringComparer.Ordinal)
            ? name
            : Result.Failure<string>(ConnectionErrors.SecretUnknown(name ?? string.Empty));

#pragma warning disable CS8618 // Used by EF Core only.
    private ConnectionSecret()
    {
    }
#pragma warning restore CS8618
}
