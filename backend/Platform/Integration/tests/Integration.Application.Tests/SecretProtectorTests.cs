using System.Security.Cryptography;
using System.Text;
using Integration.Domain.Secrets;
using Integration.Infrastructure.Secrets;
using Microsoft.Extensions.Options;

namespace Integration.Application.Tests;

/// <summary>docs/plans/INTEGRATION-PLAN.md D16: AES-256-GCM with key ids, rotation, tamper detection, and the key options' rules.</summary>
public sealed class SecretProtectorTests
{
    private static readonly string KeyA = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string KeyB = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static AesGcmSecretProtector Protector(params (string Id, string Key, bool Active)[] keys) =>
        new(Options.Create(Keys(keys)));

    private static SecretKeyOptions Keys(params (string Id, string Key, bool Active)[] keys) =>
        new() { Keys = [.. keys.Select(k => new SecretKeyOptions.SecretKey { Id = k.Id, Key = k.Key, Active = k.Active })] };

    [Fact]
    public void A_value_round_trips_and_is_not_stored_in_clear()
    {
        var protector = Protector(("k1", KeyA, true));

        var stored = protector.Protect("s3cr3t-api-key");

        Assert.Equal("k1", stored.KeyId);
        Assert.Equal(12, stored.Nonce.Length);
        Assert.Equal("s3cr3t-api-key".Length + 16, stored.CipherText.Length);
        Assert.DoesNotContain("s3cr3t", Encoding.UTF8.GetString(stored.CipherText), StringComparison.Ordinal);
        Assert.Equal("s3cr3t-api-key", protector.Unprotect(stored));
    }

    [Fact]
    public void Every_encryption_uses_a_fresh_nonce()
    {
        var protector = Protector(("k1", KeyA, true));

        var first = protector.Protect("same");
        var second = protector.Protect("same");

        Assert.NotEqual(first.Nonce, second.Nonce);
        Assert.NotEqual(first.CipherText, second.CipherText);
    }

    [Fact]
    public void A_changed_cipher_text_fails_to_decrypt()
    {
        var protector = Protector(("k1", KeyA, true));
        var stored = protector.Protect("value");
        var tampered = (byte[])stored.CipherText.Clone();
        tampered[0] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(stored with { CipherText = tampered }));
    }

    [Fact]
    public void A_row_whose_key_id_was_swapped_fails_to_decrypt_even_with_the_same_key_bytes()
    {
        // Same key bytes under two ids: the key id is associated data, so relabelling a row is detected.
        var protector = Protector(("k1", KeyA, true), ("k2", KeyA, false));
        var stored = protector.Protect("value");

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(stored with { KeyId = "k2" }));
    }

    [Fact]
    public void An_unknown_key_id_names_the_key_and_never_the_value()
    {
        var protector = Protector(("k1", KeyA, true));
        var stored = new EncryptedValue(new byte[20], new byte[12], "gone");

        var exception = Assert.Throws<SecretKeyUnknownException>(() => protector.Unprotect(stored));

        Assert.Equal("gone", exception.KeyId);
        Assert.False(protector.IsKnownKey("gone"));
    }

    [Fact]
    public void Rotation_old_values_still_decrypt_and_new_values_use_the_new_key()
    {
        var before = Protector(("k1", KeyA, true));
        var old = before.Protect("value");

        var after = Protector(("k1", KeyA, false), ("k2", KeyB, true));
        var reEncrypted = after.Protect(after.Unprotect(old));

        Assert.Equal("value", after.Unprotect(old));
        Assert.Equal("k2", after.ActiveKeyId);
        Assert.Equal("k2", reEncrypted.KeyId);

        // Once k1 is removed, only re-encrypted rows still decrypt.
        var final = Protector(("k2", KeyB, true));
        Assert.Equal("value", final.Unprotect(reEncrypted));
        Assert.Throws<SecretKeyUnknownException>(() => final.Unprotect(old));
    }

    [Fact]
    public void Encrypted_values_never_print_their_bytes()
    {
        var stored = Protector(("k1", KeyA, true)).Protect("value");

        Assert.Equal("EncryptedValue(KeyId = k1)", stored.ToString());
        Assert.DoesNotContain(KeyA, new SecretKeyOptions.SecretKey { Id = "k1", Key = KeyA, Active = true }.ToString(), StringComparison.Ordinal);
    }

    public static TheoryData<SecretKeyOptions, string> InvalidOptions() => new()
    {
        { Keys(), "at least one key" },
        { Keys(("k1", KeyA, false)), "exactly one active key" },
        { Keys(("k1", KeyA, true), ("k2", KeyB, true)), "exactly one active key" },
        { Keys(("k1", KeyA, true), ("k1", KeyB, false)), "listed twice" },
        { Keys(("bad id!", KeyA, true)), "must be 1-50" },
        { Keys(("k1", Convert.ToBase64String(new byte[16]), true)), "exactly 32 bytes" },
        { Keys(("k1", "not base64", true)), "exactly 32 bytes" },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Invalid_key_options_refuse_to_start(SecretKeyOptions options, string message)
    {
        var result = new SecretKeyOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains(message, StringComparison.Ordinal));
        Assert.All(result.Failures!, f => Assert.DoesNotContain(KeyB, f, StringComparison.Ordinal));
    }

    [Fact]
    public void Valid_key_options_pass() =>
        Assert.True(new SecretKeyOptionsValidator().Validate(null, Keys(("k1", KeyA, false), ("k2", KeyB, true))).Succeeded);
}
