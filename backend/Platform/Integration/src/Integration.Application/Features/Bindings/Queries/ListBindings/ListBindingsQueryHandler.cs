using BB.Domain;
using Integration.Application.Features.Connectors;
using Integration.Contracts.Operations;
using Integration.Domain.Bindings;

namespace Integration.Application.Features.Bindings.Queries.ListBindings;

/// <summary>Every capability of the contract with its binding (or none).</summary>
public sealed class ListBindingsQueryHandler(IBindingReadStore store)
{
    public async Task<IReadOnlyList<BindingDto>> Handle(CancellationToken cancellationToken)
    {
        var rows = await store.ListAsync(cancellationToken);
        return IntegrationCapabilities.All
            .Select(capability => ToDto(capability, rows.FirstOrDefault(r => r.CapabilityId == capability)))
            .ToList();
    }

    public async Task<Result<BindingDto>> Handle(string capabilityId, CancellationToken cancellationToken)
    {
        if (!IntegrationCapabilities.All.Contains(capabilityId, StringComparer.Ordinal))
        {
            return BindingErrors.CapabilityUnknown(capabilityId);
        }

        var rows = await store.ListAsync(cancellationToken);
        return ToDto(capabilityId, rows.FirstOrDefault(r => r.CapabilityId == capabilityId));
    }

    private static BindingDto ToDto(string capabilityId, BindingRow? row) => new(
        capabilityId,
        [.. IntegrationOperations.All.Where(o => o.CapabilityId == capabilityId).Select(OperationDto.From)],
        row?.ConnectionId,
        row?.Enabled ?? false,
        row?.Version,
        row?.ChangedAtUtc,
        row?.ChangedBy);
}
