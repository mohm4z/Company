using Integration.Application.Abstractions;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;

namespace Integration.Application.Features.Secrets.Commands.ReEncryptSecrets;

/// <summary>What "re-encrypt all secrets" did.</summary>
public sealed record ReEncryptSecretsResult(string ActiveKeyId, int SecretsReEncrypted, int PartnerKeysReEncrypted, int AlreadyCurrent);

/// <summary>
/// Key rotation (docs/plans/INTEGRATION-PLAN.md D16, §10): after a new active key is added to <c>Integration:Secrets:Keys</c>,
/// re-encrypts every connection secret and partner key that still uses an older key, in one transaction. Values do not
/// change, so no cache needs dropping. The old key can be removed from the configuration once this reports zero left.
/// </summary>
public sealed class ReEncryptSecretsCommandHandler(
    ISecretRepository secrets, IPartnerKeyRepository partnerKeys, ISecretProtector protector, IUnitOfWork unitOfWork)
{
    public async Task<ReEncryptSecretsResult> Handle(CancellationToken cancellationToken)
    {
        var active = protector.ActiveKeyId;
        var current = 0;
        var secretCount = 0;
        foreach (var secret in await secrets.ListAllAsync(cancellationToken))
        {
            if (secret.KeyId == active)
            {
                current++;
                continue;
            }

            secret.ReEncrypt(protector.Protect(protector.Unprotect(secret.Value)));
            secretCount++;
        }

        var keyCount = 0;
        foreach (var key in await partnerKeys.ListAllAsync(cancellationToken))
        {
            if (key.SecretKeyId == active)
            {
                current++;
                continue;
            }

            key.ReEncrypt(protector.Protect(protector.Unprotect(key.Secret)));
            keyCount++;
        }

        if (secretCount + keyCount > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new ReEncryptSecretsResult(active, secretCount, keyCount, current);
    }
}
