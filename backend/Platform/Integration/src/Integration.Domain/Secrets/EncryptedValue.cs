namespace Integration.Domain.Secrets;

/// <summary>
/// A secret as stored (docs/plans/INTEGRATION-PLAN.md D16): AES-256-GCM cipher text with its 16-byte tag appended, the 12-byte
/// nonce, and the id of the master key that encrypted it. Never holds or prints the plain value.
/// </summary>
public sealed record EncryptedValue(byte[] CipherText, byte[] Nonce, string KeyId)
{
    public override string ToString() => $"EncryptedValue(KeyId = {KeyId})";
}
