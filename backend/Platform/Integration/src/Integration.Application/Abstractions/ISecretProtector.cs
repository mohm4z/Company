using Integration.Domain.Secrets;

namespace Integration.Application.Abstractions;

/// <summary>
/// Encrypts and decrypts secrets with the master keys of <c>Integration:Secrets:Keys</c> (docs/plans/INTEGRATION-PLAN.md D16):
/// AES-256-GCM, a fresh nonce per value, the active key for new values, the row's key id to decrypt.
/// </summary>
public interface ISecretProtector
{
    /// <summary>Id of the key new values are encrypted with.</summary>
    string ActiveKeyId { get; }

    bool IsKnownKey(string keyId);

    EncryptedValue Protect(string plaintext);

    /// <summary>The plain value; throws when the key id is unknown or the value was tampered with.</summary>
    string Unprotect(EncryptedValue value);
}
