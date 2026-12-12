using Confluent.Kafka;

namespace BB.Messaging;

/// <summary>Settings of the "Kafka" configuration section.</summary>
public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    /// <summary>Comma-separated broker list, e.g. <c>localhost:9092</c>. Required.</summary>
    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>Name of this service in broker logs and metrics, e.g. <c>inventory-api</c>.</summary>
    public string ClientId { get; set; } = "company-service";

    /// <summary>Consumer group of this service's consumers. Every instance of the service shares it.</summary>
    public string ConsumerGroupId { get; set; } = string.Empty;

    /// <summary>
    /// Fallback poll of the outbox publisher. Commits in this process wake it at once; the poll retries failed sends
    /// (e.g. while Kafka was down) and picks up rows written by other processes.
    /// </summary>
    public TimeSpan OutboxPollingInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Most outbox messages sent per round.</summary>
    public int OutboxBatchSize { get; set; } = 50;

    /// <summary>Optional encoded key, header and value byte budget. Oversized records park their topic/key until redrive.</summary>
    public int? OutboxMaxEnvelopeBytes { get; set; }

    /// <summary>Wait before a consumer retries a message whose handler failed.</summary>
    public TimeSpan ConsumerRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Attempts at one message before an inbox consumer moves it to <c>{topic}.dlq</c> and goes on with the partition
    /// (round-2 A-03). Only while the service's database answers: when it does not, the failure is the database's,
    /// not the message's, and the consumer keeps retrying. 0 = never dead-letter (retry for ever).
    /// </summary>
    public int ConsumerMaxAttempts { get; set; } = 10;

    /// <summary>
    /// How clients talk to the brokers (round-2 A-04). <c>SaslSsl</c> in every shared environment: TLS on the wire and a
    /// user per service, so the broker's ACLs decide who may write which topic (only Authorization may write
    /// <c>authz.effective-permissions.v1</c>). <c>Plaintext</c> is refused outside Development unless
    /// <see cref="AllowPlaintext"/> says otherwise.
    /// </summary>
    public SecurityProtocol SecurityProtocol { get; set; } = SecurityProtocol.Plaintext;

    /// <summary>SASL mechanism for <c>SaslSsl</c> / <c>SaslPlaintext</c>.</summary>
    public SaslMechanism SaslMechanism { get; set; } = SaslMechanism.ScramSha512;

    /// <summary>This service's Kafka user (one user per service, so ACLs can tell them apart).</summary>
    public string? SaslUsername { get; set; }

    /// <summary>From a secret, never from appsettings.json.</summary>
    public string? SaslPassword { get; set; }

    /// <summary>PEM file of the CA that signed the brokers' certificates; empty = the system store.</summary>
    public string? SslCaLocation { get; set; }

    /// <summary>Client certificate (PEM) for mutual TLS instead of, or as well as, SASL. Optional.</summary>
    public string? SslCertificateLocation { get; set; }

    /// <summary>Private key (PEM) of <see cref="SslCertificateLocation"/>.</summary>
    public string? SslKeyLocation { get; set; }

    /// <summary>Password of <see cref="SslKeyLocation"/>, if it has one.</summary>
    public string? SslKeyPassword { get; set; }

    /// <summary>
    /// Lets an environment other than Development run on <c>Plaintext</c> (the local many-pod compose). Never in
    /// staging or production: anyone who reaches the broker could then publish permission snapshots.
    /// </summary>
    public bool AllowPlaintext { get; set; }

    /// <summary>Suffix of the dead-letter topic of each consumed topic, e.g. <c>inventory.warehouses.v1.dlq</c>.</summary>
    public string DeadLetterTopicSuffix { get; set; } = ".dlq";
}
