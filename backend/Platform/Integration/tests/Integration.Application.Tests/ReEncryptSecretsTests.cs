using System.Security.Cryptography;
using Integration.Application.Abstractions;
using Integration.Application.Features.Secrets.Commands.ReEncryptSecrets;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;
using Integration.Infrastructure.Secrets;
using Microsoft.Extensions.Options;

namespace Integration.Application.Tests;

/// <summary>docs/plans/INTEGRATION-PLAN.md D16: "re-encrypt all secrets" moves every row to the active key, values unchanged.</summary>
public sealed class ReEncryptSecretsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string Old = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string New = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static AesGcmSecretProtector Protector(params (string Id, string Key, bool Active)[] keys) =>
        new(Options.Create(new SecretKeyOptions { Keys = [.. keys.Select(k => new SecretKeyOptions.SecretKey { Id = k.Id, Key = k.Key, Active = k.Active })] }));

    [Fact]
    public async Task Rows_on_an_old_key_move_to_the_active_key_and_keep_their_value()
    {
        var before = Protector(("k1", Old, true));
        var secrets = new Secrets(
            ConnectionSecret.Create("mockpartner", "ApiKey", before.Protect("api-key-value"), Now, "u"),
            ConnectionSecret.Create("other", "ApiKey", before.Protect("other-value"), Now, "u"));
        var partnerKeys = new PartnerKeys(PartnerKey.Create("key-1", "partner", before.Protect("hmac-value"), Now, null));
        var unitOfWork = new UnitOfWork();
        var after = Protector(("k1", Old, false), ("k2", New, true));

        var result = await new ReEncryptSecretsCommandHandler(secrets, partnerKeys, after, unitOfWork).Handle(CancellationToken.None);

        Assert.Equal(new ReEncryptSecretsResult("k2", 2, 1, 0), result);
        Assert.Equal(1, unitOfWork.Saves);
        var final = Protector(("k2", New, true));
        Assert.All(secrets.Rows, s => Assert.Equal("k2", s.KeyId));
        Assert.Equal(["api-key-value", "other-value"], secrets.Rows.Select(s => final.Unprotect(s.Value)));
        Assert.Equal("hmac-value", final.Unprotect(partnerKeys.Rows[0].Secret));

        // Run again: nothing left to move, nothing saved.
        var again = await new ReEncryptSecretsCommandHandler(secrets, partnerKeys, after, unitOfWork).Handle(CancellationToken.None);
        Assert.Equal(new ReEncryptSecretsResult("k2", 0, 0, 3), again);
        Assert.Equal(1, unitOfWork.Saves);
    }

    private sealed class Secrets(params ConnectionSecret[] rows) : ISecretRepository
    {
        public List<ConnectionSecret> Rows { get; } = [.. rows];

        public Task<ConnectionSecret?> GetAsync(string connectionId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.ConnectionId == connectionId && r.Name == name));

        public Task<IReadOnlyList<ConnectionSecret>> ListAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConnectionSecret>>(Rows);

        public void Add(ConnectionSecret secret) => Rows.Add(secret);
    }

    private sealed class PartnerKeys(params PartnerKey[] rows) : IPartnerKeyRepository
    {
        public List<PartnerKey> Rows { get; } = [.. rows];

        public Task<IReadOnlyList<PartnerKey>> ListAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PartnerKey>>(Rows);
    }

    private sealed class UnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(0);
        }
    }
}
