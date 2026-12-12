using System.ComponentModel.DataAnnotations;
using Integration.Application.Features.Connectors;

namespace Integration.Application.Features.Bindings;

/// <summary>
/// A capability and the connection that serves it (docs/plans/INTEGRATION-PLAN.md §11 <c>GET /integration/bindings</c>). Every
/// capability of the contract is listed; <see cref="ConnectionId"/> is null while it is not bound (calls get
/// <c>NotConfigured</c>). <see cref="Version"/> goes back in <c>If-Match</c>.
/// </summary>
public sealed record BindingDto(
    string CapabilityId,
    IReadOnlyList<OperationDto> Operations,
    string? ConnectionId,
    bool Enabled,
    long? Version,
    DateTime? ChangedAtUtc,
    string? ChangedBy)
{
    /// <summary>What the caller may do: <c>edit</c> (bind to another connection, enable or disable) with Integration.Connections.Manage.</summary>
    [Required]
    public IReadOnlyList<string> Actions { get; init; } = [];
}
