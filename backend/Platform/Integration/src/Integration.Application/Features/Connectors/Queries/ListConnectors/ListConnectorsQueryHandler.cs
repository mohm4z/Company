using Integration.Application.Abstractions;
using Integration.Connectors.Abstractions.Settings;

namespace Integration.Application.Features.Connectors.Queries.ListConnectors;

/// <summary>The connector catalog, from code (no database).</summary>
public sealed class ListConnectorsQueryHandler(IConnectorCatalog catalog)
{
    public IReadOnlyList<ConnectorDto> Handle() =>
        catalog.Connectors
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => new ConnectorDto(
                c.Id, c.NameEn, c.NameAr, c.Vendor, c.Version,
                [.. c.Capabilities()],
                [.. c.OperationInfos().Select(OperationDto.From)],
                SettingsSchema.For(c.SettingsType),
                c.SecretNames, c.InboundEvents, c.InboundQueries))
            .ToList();
}
