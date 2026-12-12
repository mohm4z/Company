using System.Security.Cryptography;
using System.Text;
using Integration.Application.Abstractions;
using Integration.Domain.Secrets;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Secrets;

/// <summary>
/// AES-256-GCM (docs/plans/INTEGRATION-PLAN.md D16): a random 12-byte nonce per value, a 16-byte tag appended to the cipher
/// text, and the key id as associated data, so a row whose key id was changed fails to decrypt instead of decrypting
/// under another key. Keys live only in this object's memory.
/// </summary>
internal sealed class AesGcmSecretProtector : ISecretProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly Dictionary<string, byte[]> _keys;

    public AesGcmSecretProtector(IOptions<SecretKeyOptions> options)
    {
        var keys = options.Value.Keys;
        _keys = keys.ToDictionary(k => k.Id, k => Convert.FromBase64String(k.Key), StringComparer.Ordinal);
        ActiveKeyId = keys.Single(k => k.Active).Id;
    }

    public string ActiveKeyId { get; }

    public bool IsKnownKey(string keyId) => _keys.ContainsKey(keyId);

    public EncryptedValue Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var output = new byte[plain.Length + TagSize];
        using (var aes = new AesGcm(_keys[ActiveKeyId], TagSize))
        {
            aes.Encrypt(nonce, plain, output.AsSpan(0, plain.Length), output.AsSpan(plain.Length), AssociatedData(ActiveKeyId));
        }

        CryptographicOperations.ZeroMemory(plain);
        return new EncryptedValue(output, nonce, ActiveKeyId);
    }

    public string Unprotect(EncryptedValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!_keys.TryGetValue(value.KeyId, out var key))
        {
            throw new SecretKeyUnknownException(value.KeyId);
        }

        if (value.Nonce.Length != NonceSize || value.CipherText.Length < TagSize)
        {
            throw new CryptographicException("The stored secret is malformed.");
        }

        var length = value.CipherText.Length - TagSize;
        var plain = new byte[length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(value.Nonce, value.CipherText.AsSpan(0, length), value.CipherText.AsSpan(length), plain, AssociatedData(value.KeyId));
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] AssociatedData(string keyId) => Encoding.UTF8.GetBytes("integration-secret:" + keyId);
}

/// <summary>A stored secret names a master key that is not configured (removed too early, or a wrong environment).</summary>
public sealed class SecretKeyUnknownException(string keyId)
    : CryptographicException($"Secret key id '{keyId}' is not configured in {SecretKeyOptions.SectionName}:Keys.")
{
    public string KeyId { get; } = keyId;
}
