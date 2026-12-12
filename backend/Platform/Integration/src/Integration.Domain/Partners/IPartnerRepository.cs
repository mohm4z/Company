namespace Integration.Domain.Partners;

/// <summary>Partners and their keys (docs/plans/INTEGRATION-PLAN.md §9).</summary>
public interface IPartnerRepository
{
    Task<Partner?> GetAsync(string id, CancellationToken cancellationToken);

    void Add(Partner partner);

    Task<IReadOnlyList<PartnerKey>> ListKeysAsync(string partnerId, CancellationToken cancellationToken);

    void AddKey(PartnerKey key);
}
