using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using BB.Redis.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace BB.Redis.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §8 "Data Protection key rings": <see cref="PlatformDataProtection.AddPlatformDataProtection"/>
/// keeps the ring in the Coordination Redis and encrypts it at rest with a certificate, required outside Development.
/// The shared ring itself is exercised with two Web.Bff hosts (Web.Bff.Tests, SharedStateTests).
/// </summary>
public sealed class DataProtectionTests : IDisposable
{
    private readonly string _pfx = Path.Combine(Path.GetTempPath(), $"dp-test-{Guid.NewGuid():N}.pfx");

    public DataProtectionTests()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Data Protection test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(_pfx, certificate.Export(X509ContentType.Pfx, "secret"));
    }

    public void Dispose() => File.Delete(_pfx);

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Outside_Development_the_certificate_is_required(string environment)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Register(environment, certificate: false));

        Assert.Contains("DataProtection:CertificatePath is required outside Development", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_certificate_stops_the_start_without_echoing_the_path_or_password()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Register("Production", certificate: true, password: "wrong"));

        Assert.DoesNotContain("wrong", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_pfx, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void In_Development_without_a_certificate_the_ring_is_in_Redis_unencrypted()
    {
        using var provider = Register("Development", certificate: false);
        var options = provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value;

        Assert.IsType<CoordinationXmlRepository>(options.XmlRepository);
        Assert.Null(options.XmlEncryptor);
    }

    [Fact]
    public void With_the_certificate_every_key_is_encrypted_at_rest_and_decrypts_again()
    {
        using var provider = Register("Production", certificate: true);
        var options = provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        var key = new XElement("key", new XElement("masterKey", "c2VjcmV0LWtleS1tYXRlcmlhbA=="));

        var encrypted = options.XmlEncryptor!.Encrypt(key);
        var decryptor = (IXmlDecryptor)ActivatorUtilities.CreateInstance(provider, encrypted.DecryptorType);

        Assert.Contains("EncryptedData", encrypted.EncryptedElement.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("c2VjcmV0LWtleS1tYXRlcmlhbA==", encrypted.EncryptedElement.ToString(), StringComparison.Ordinal);
        Assert.Equal(key.ToString(), decryptor.Decrypt(encrypted.EncryptedElement).ToString());
    }

    [Fact]
    public void Without_a_Coordination_connection_the_ring_fails_at_once_instead_of_waiting_for_the_command_timeout()
    {
        using var provider = Register("Development", certificate: false, redis: "127.0.0.1:1");
        var repository = provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository!;
        // The multiplexer exists (its first connect attempt failed): from then on every read fails at once.
        Assert.Throws<RedisConnectionException>(() => repository.GetAllElements());

        var watch = Stopwatch.StartNew();
        Assert.Throws<RedisConnectionException>(() => repository.GetAllElements());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"took {watch.Elapsed}");
    }

    private ServiceProvider Register(string environment, bool certificate, string? password = "secret", string redis = "localhost:6379,password=x")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Redis:Environment"] = "test",
            ["Redis:Cache:ConnectionString"] = redis,
            ["Redis:Coordination:ConnectionString"] = redis,
            ["DataProtection:CertificatePath"] = certificate ? _pfx : null,
            ["DataProtection:CertificatePassword"] = password,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var hostEnvironment = new TestEnvironment(environment);
        services.AddSingleton<IHostEnvironment>(hostEnvironment);
        services.AddPlatformDataProtection(configuration, hostEnvironment, "Company.Test", "test-app");
        return services.BuildServiceProvider();
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "BB.Redis.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
