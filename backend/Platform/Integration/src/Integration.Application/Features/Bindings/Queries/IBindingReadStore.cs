namespace Integration.Application.Features.Bindings.Queries;

public interface IBindingReadStore
{
    Task<IReadOnlyList<BindingRow>> ListAsync(CancellationToken cancellationToken);
}

public sealed record BindingRow(string CapabilityId, string ConnectionId, bool Enabled, long Version, DateTime ChangedAtUtc, string ChangedBy);
