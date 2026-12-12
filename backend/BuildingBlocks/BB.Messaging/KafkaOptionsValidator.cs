using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BB.Messaging;

/// <summary>
/// Checked at start (round-2 A-04): SASL needs a user and a password, and <c>Plaintext</c> is refused outside
/// Development unless <see cref="KafkaOptions.AllowPlaintext"/> is set. Without a host (plain DI in tests) the
/// environment rule is not applied.
/// </summary>
internal sealed class KafkaOptionsValidator(IServiceProvider services) : IValidateOptions<KafkaOptions>
{
    public ValidateOptionsResult Validate(string? name, KafkaOptions options)
    {
        var errors = new List<string>();
        var section = KafkaOptions.SectionName;

        if (string.IsNullOrWhiteSpace(options.BootstrapServers))
        {
            errors.Add($"'{section}:{nameof(KafkaOptions.BootstrapServers)}' is not configured.");
        }

        if (options.SecurityProtocol is SecurityProtocol.SaslSsl or SecurityProtocol.SaslPlaintext
            && (string.IsNullOrWhiteSpace(options.SaslUsername) || string.IsNullOrWhiteSpace(options.SaslPassword)))
        {
            errors.Add($"'{section}:{nameof(KafkaOptions.SecurityProtocol)}' is {options.SecurityProtocol}: set "
                + $"'{section}:{nameof(KafkaOptions.SaslUsername)}' and '{section}:{nameof(KafkaOptions.SaslPassword)}'.");
        }

        if (!string.IsNullOrWhiteSpace(options.SslCertificateLocation) != !string.IsNullOrWhiteSpace(options.SslKeyLocation))
        {
            errors.Add($"'{section}:{nameof(KafkaOptions.SslCertificateLocation)}' and '{section}:{nameof(KafkaOptions.SslKeyLocation)}' go together.");
        }

        var environment = services.GetService<IHostEnvironment>();
        if (environment is not null
            && !environment.IsDevelopment()
            && options.SecurityProtocol is SecurityProtocol.Plaintext or SecurityProtocol.SaslPlaintext
            && !options.AllowPlaintext)
        {
            errors.Add($"'{section}:{nameof(KafkaOptions.SecurityProtocol)}' is {options.SecurityProtocol} in {environment.EnvironmentName}: "
                + "anyone who reaches the broker could read every event and publish permission snapshots. Use SaslSsl, or set "
                + $"'{section}:{nameof(KafkaOptions.AllowPlaintext)}' for a local test environment only.");
        }

        if (options.OutboxMaxEnvelopeBytes is <= 0)
        {
            errors.Add($"'{section}:{nameof(KafkaOptions.OutboxMaxEnvelopeBytes)}' must be positive when set.");
        }

        if (options.ConsumerMaxAttempts < 0)
        {
            errors.Add($"'{section}:{nameof(KafkaOptions.ConsumerMaxAttempts)}' must be 0 (never dead-letter) or more.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
