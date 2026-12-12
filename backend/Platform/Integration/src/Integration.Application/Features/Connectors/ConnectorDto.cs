using System.Text.Json.Nodes;
using Integration.Contracts.Operations;

namespace Integration.Application.Features.Connectors;

/// <summary>A connector of the catalog (docs/plans/INTEGRATION-PLAN.md §11 <c>GET /integration/connectors</c>).</summary>
public sealed record ConnectorDto(
    string Id,
    string NameEn,
    string NameAr,
    string Vendor,
    string Version,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<OperationDto> Operations,
    JsonObject SettingsSchema,
    IReadOnlyList<string> SecretNames,
    IReadOnlyList<string> InboundEvents,
    IReadOnlyList<string> InboundQueries);

/// <summary>A capability operation and its mode.</summary>
public sealed record OperationDto(string Id, string CapabilityId, OperationMode Mode, bool Idempotent)
{
    public static OperationDto From(OperationInfo info) => new(info.Id, info.CapabilityId, info.Mode, info.Idempotent);
}
