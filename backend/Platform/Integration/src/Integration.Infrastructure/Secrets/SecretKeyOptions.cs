using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Secrets;

/// <summary>
/// <c>Integration:Secrets</c> (docs/plans/INTEGRATION-PLAN.md D16, §10): the master keys that encrypt connection secrets and
/// partner keys. In Kubernetes they come from a Secret; development has a throwaway key in appsettings.Development.json.
/// <code>
/// "Integration": { "Secrets": { "Keys": [
///   { "Id": "k2026-12", "Key": "&lt;base64 of 32 random bytes&gt;", "Active": true },
///   { "Id": "k2026-06", "Key": "...", "Active": false }   // kept until "re-encrypt all secrets" moved every row
/// ] } }
/// </code>
/// Rotation: add a new key with <c>Active: true</c> (the old one becomes <c>false</c>), deploy, run
/// <c>POST /integration/secrets/re-encrypt</c>, then remove the old key. The app refuses to start while a stored row
/// uses a key id that is not listed.
/// </summary>
public sealed class SecretKeyOptions
{
    public const string SectionName = "Integration:Secrets";

    public List<SecretKey> Keys { get; set; } = [];

    public sealed class SecretKey
    {
        public string Id { get; set; } = string.Empty;

        /// <summary>Base64 of exactly 32 bytes (AES-256).</summary>
        public string Key { get; set; } = string.Empty;

        public bool Active { get; set; }

        /// <summary>Never prints the key.</summary>
        public override string ToString() => $"SecretKey {{ Id = {Id}, Active = {Active} }}";
    }
}

/// <summary>Refuses to start with no key, no or several active keys, duplicate ids or a key that is not 32 bytes.</summary>
internal sealed partial class SecretKeyOptionsValidator : IValidateOptions<SecretKeyOptions>
{
    public ValidateOptionsResult Validate(string? name, SecretKeyOptions options)
    {
        var failures = new List<string>();
        if (options.Keys.Count == 0)
        {
            failures.Add($"{SecretKeyOptions.SectionName}:Keys needs at least one key (id, base64 32-byte key, active).");
        }

        var active = options.Keys.Count(k => k.Active);
        if (options.Keys.Count > 0 && active != 1)
        {
            failures.Add($"{SecretKeyOptions.SectionName}:Keys must have exactly one active key (found {active}).");
        }

        foreach (var key in options.Keys)
        {
            if (!IdPattern().IsMatch(key.Id))
            {
                failures.Add($"{SecretKeyOptions.SectionName}:Keys: id '{key.Id}' must be 1-50 letters, digits, '.', '_' or '-'.");
            }

            if (!IsAes256Key(key.Key))
            {
                // Never echo the value.
                failures.Add($"{SecretKeyOptions.SectionName}:Keys: key '{key.Id}' must be base64 of exactly 32 bytes.");
            }
        }

        foreach (var duplicate in options.Keys.GroupBy(k => k.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            failures.Add($"{SecretKeyOptions.SectionName}:Keys: id '{duplicate.Key}' is listed twice.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsAes256Key(string value)
    {
        Span<byte> bytes = stackalloc byte[48];
        return Convert.TryFromBase64String(value ?? string.Empty, bytes, out var written) && written == 32;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,50}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
