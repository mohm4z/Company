using Integration.Domain.Secrets;

namespace Integration.Domain.Partners;

/// <summary>
/// An API key of a partner (docs/plans/INTEGRATION-PLAN.md D13, §9 <c>INT_PARTNER_KEYS</c>): the public key id sent in
/// <c>X-Partner-Key</c> and the HMAC secret, encrypted like connection secrets (it must be decryptable to verify
/// signatures). At most two active keys per partner (rotation). Used from phase I5.
/// </summary>
public sealed class PartnerKey
{
    private PartnerKey(string keyId, string partnerId, EncryptedValue secret, DateTime nowUtc, DateTime? expiresAtUtc)
    {
        KeyId = keyId;
        PartnerId = partnerId;
        CipherText = secret.CipherText;
        Nonce = secret.Nonce;
        SecretKeyId = secret.KeyId;
        CreatedAtUtc = nowUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public string KeyId { get; private init; }

    public string PartnerId { get; private init; }

    public byte[] CipherText { get; private set; }

    public byte[] Nonce { get; private set; }

    /// <summary>The master key that encrypted the HMAC secret (not the partner's key id).</summary>
    public string SecretKeyId { get; private set; }

    public DateTime CreatedAtUtc { get; private init; }

    public DateTime? ExpiresAtUtc { get; private set; }

    public DateTime? RevokedAtUtc { get; private set; }

    public EncryptedValue Secret => new(CipherText, Nonce, SecretKeyId);

    public static PartnerKey Create(string keyId, string partnerId, EncryptedValue secret, DateTime nowUtc, DateTime? expiresAtUtc) =>
        new(keyId, partnerId, secret, nowUtc, expiresAtUtc);

    /// <summary>The same HMAC secret under another master key (key rotation).</summary>
    /// <summary>Signatures made with this key are accepted at <paramref name="nowUtc"/>.</summary>
    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && (ExpiresAtUtc is null || ExpiresAtUtc > nowUtc);

    /// <summary>Stops the key at once (every Gateway pod within about a second). False when it was revoked already.</summary>
    public bool Revoke(DateTime nowUtc)
    {
        if (RevokedAtUtc is not null)
        {
            return false;
        }

        RevokedAtUtc = nowUtc;
        return true;
    }

    public void ReEncrypt(EncryptedValue secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        (CipherText, Nonce, SecretKeyId) = (secret.CipherText, secret.Nonce, secret.KeyId);
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private PartnerKey()
    {
    }
#pragma warning restore CS8618
}
