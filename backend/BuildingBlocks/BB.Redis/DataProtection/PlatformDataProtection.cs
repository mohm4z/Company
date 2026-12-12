using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace BB.Redis.DataProtection;

/// <summary>
/// Settings of the <c>DataProtection</c> section: the certificate that encrypts the key ring at rest
/// (docs/plans/CACHING-REALTIME-PLAN.md §8 "Data Protection key rings"). In Kubernetes the PFX comes from a secret mounted as a
/// file. Required outside Development; optional in Development (keys are then stored unencrypted in the local Redis).
/// </summary>
public sealed class PlatformDataProtectionOptions
{
    public const string SectionName = "DataProtection";

    /// <summary>Path of a PKCS#12 (.pfx) file with an RSA key pair. Never logged.</summary>
    public string? CertificatePath { get; set; }

    /// <summary>Password of <see cref="CertificatePath"/>, from a secret store.</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>
    /// Earlier certificates, only to decrypt keys written before a certificate rotation (same password rules: each entry is
    /// <c>path</c> or <c>path|password</c>). Remove an entry once every key it protects has expired (90 days).
    /// </summary>
    public List<string> PreviousCertificates { get; set; } = [];
}

/// <summary>A key ring shared by every pod of one application, kept in the Coordination Redis.</summary>
public static class PlatformDataProtection
{
    /// <summary>
    /// ASP.NET Core Data Protection for <paramref name="applicationName"/> with its key ring in the Coordination Redis
    /// under <c>{env}:dp:{ring}</c> (a Redis list that has no TTL: losing it signs everybody out), so every pod reads the
    /// cookies of every other pod and a rolling deploy keeps them readable. Outside Development the keys are encrypted at
    /// rest with the certificate of the <c>DataProtection</c> section; without it the service does not start.
    /// Each application has its own ring (<c>web-bff</c>, <c>identity</c>); never share one between applications.
    /// </summary>
    public static IDataProtectionBuilder AddPlatformDataProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        string applicationName,
        string ring)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        ArgumentException.ThrowIfNullOrWhiteSpace(ring);
        services.AddPlatformRedis(configuration);

        var builder = services.AddDataProtection().SetApplicationName(applicationName);

        // The repository asks for the database on every read and write, so a pod that started while Redis was down picks
        // the ring up once Redis is back. Keys already loaded keep working while Redis is down (cached up to 24 h).
        services.AddOptions<KeyManagementOptions>()
            .Configure<IRedisConnections, RedisKeyspace>((options, redis, keyspace) =>
                options.XmlRepository = new CoordinationXmlRepository(redis, keyspace.DataProtectionKey(ring)));

        var settings = configuration.GetSection(PlatformDataProtectionOptions.SectionName).Get<PlatformDataProtectionOptions>()
            ?? new PlatformDataProtectionOptions();
        if (string.IsNullOrWhiteSpace(settings.CertificatePath))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    $"{PlatformDataProtectionOptions.SectionName}:{nameof(PlatformDataProtectionOptions.CertificatePath)} is required outside "
                    + "Development: the certificate that encrypts the Data Protection keys at rest.");
            }

            return builder;
        }

        builder.ProtectKeysWithCertificate(Load(settings.CertificatePath, settings.CertificatePassword));
        if (settings.PreviousCertificates.Count > 0)
        {
            builder.UnprotectKeysWithAnyCertificate([.. settings.PreviousCertificates.Select(entry =>
            {
                var parts = entry.Split('|', 2);
                return Load(parts[0], parts.Length > 1 ? parts[1] : null);
            })]);
        }

        return builder;
    }

    private static X509Certificate2 Load(string path, string? password)
    {
        X509Certificate2 certificate;
        try
        {
            // Ephemeral: the private key is never written to a key store of the machine (same as Identity's token keys).
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The {PlatformDataProtectionOptions.SectionName} certificate could not be loaded: {ex.GetType().Name}.", ex);
        }

        if (!certificate.HasPrivateKey || certificate.GetRSAPrivateKey() is null)
        {
            throw new InvalidOperationException($"The {PlatformDataProtectionOptions.SectionName} certificate needs an RSA private key.");
        }

        return certificate;
    }
}

/// <summary>
/// <see cref="RedisXmlRepository"/> on the Coordination role. The first read (Data Protection loads the ring when the host
/// starts) waits for the multiplexer's first connect attempt instead of failing because the background start has not
/// finished; after that, while the connection is down, it fails at once instead of waiting in the reconnect backlog for
/// the command timeout, so a pod without a loaded ring answers 503 quickly.
/// </summary>
/// <remarks>
/// <b>The first key of an empty ring is created by one pod only.</b> Data Protection creates a key when the ring it reads
/// has none, and uses it at once. Pods starting together on an empty ring (a new environment, a deleted ring) each
/// created their own; a pod reloads the ring for an unknown key only during a short window after its start, so later a
/// cookie written by one pod was refused by the others until their 24-hour reload (seen in phase C6). So a read that
/// finds the ring empty claims <c>{ring}:first-key</c> (SET NX, <see cref="FirstKeyClaimLifetime"/>): the pod that
/// gets it returns the empty ring, creates the key and releases the claim when it stores it; the others re-read until the
/// key is there (or the claim of a pod that died expires, then one of them claims). After
/// <see cref="FirstKeyWaitLimit"/> a waiter gives up and returns what it read, the previous behaviour, rather than not
/// starting. Later keys (rotation) are created days before they become active, so every pod has read them in time.
/// </remarks>
internal sealed class CoordinationXmlRepository(IRedisConnections redis, string key) : Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository
{
    internal static readonly TimeSpan FirstKeyClaimLifetime = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan FirstKeyWaitLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private const string ReleaseScript = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0";

    private readonly RedisXmlRepository _inner = new(() => redis.Coordination.GetDatabase(), key);
    private readonly RedisKey _claimKey = key + ":first-key";
    private readonly string _owner = Guid.NewGuid().ToString("N");
    private volatile bool _holdsClaim;

    public IReadOnlyCollection<System.Xml.Linq.XElement> GetAllElements()
    {
        EnsureConnected();
        var elements = _inner.GetAllElements();
        if (elements.Count > 0)
        {
            return elements;
        }

        var database = redis.Coordination.GetDatabase();
        var deadline = DateTime.UtcNow + FirstKeyWaitLimit;
        while (true)
        {
            if (database.StringSet(_claimKey, _owner, FirstKeyClaimLifetime, When.NotExists))
            {
                // Another pod may have stored the key between the read and the claim.
                elements = _inner.GetAllElements();
                if (elements.Count > 0)
                {
                    Release(database);
                    return elements;
                }

                _holdsClaim = true;
                return elements;
            }

            Thread.Sleep(PollInterval);
            EnsureConnected();
            elements = _inner.GetAllElements();
            if (elements.Count > 0 || DateTime.UtcNow >= deadline)
            {
                return elements;
            }
        }
    }

    public void StoreElement(System.Xml.Linq.XElement element, string friendlyName)
    {
        EnsureConnected();
        _inner.StoreElement(element, friendlyName);
        if (_holdsClaim)
        {
            Release(redis.Coordination.GetDatabase());
        }
    }

    private void Release(IDatabase database)
    {
        _holdsClaim = false;
        database.ScriptEvaluate(ReleaseScript, [_claimKey], [_owner]);
    }

    private void EnsureConnected()
    {
        // Creates the multiplexer if the background start has not yet (one connect attempt, quick when Redis is up).
        _ = redis.Coordination;
        if (!redis.IsConnected(RedisRole.Coordination))
        {
            throw new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect,
                StackExchange.Redis.CommandFlags.None,
                "The Coordination Redis (Data Protection key ring) is not connected.",
                null,
                StackExchange.Redis.CommandStatus.Unknown);
        }
    }
}
