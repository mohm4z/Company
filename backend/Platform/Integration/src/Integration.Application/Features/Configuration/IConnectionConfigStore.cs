namespace Integration.Application.Features.Configuration;

/// <summary>
/// The runtime's read of connections and bindings (docs/plans/INTEGRATION-PLAN.md §10): through <c>BB.Caching</c> (L1 per pod +
/// Redis), invalidated by <see cref="IntegrationCache"/> tags. Management reads go to the database instead.
/// </summary>
public interface IConnectionConfigStore
{
    Task<ConnectionConfig?> GetConnectionAsync(string connectionId, CancellationToken cancellationToken);

    Task<BindingConfig?> GetBindingAsync(string capabilityId, CancellationToken cancellationToken);
}
