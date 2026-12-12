namespace Integration.Domain.Partners;

public interface IPartnerKeyRepository
{
    /// <summary>Every partner key, tracked (key rotation re-encrypts them all).</summary>
    Task<IReadOnlyList<PartnerKey>> ListAllAsync(CancellationToken cancellationToken);
}
