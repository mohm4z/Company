using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.Invoke;
using Integration.Contracts.Operations;

namespace Integration.Application.Features.Callers;

/// <summary>
/// A machine client that may use Integration (docs/plans/INTEGRATION-PLAN.md §5, §11 <c>GET /integration/callers</c>), from the
/// <c>Integration:Callers</c> settings of this deployment. Read-only: the list is changed in configuration, not from the UI
/// (§19), so <see cref="Actions"/> is always empty. <see cref="UnknownCapabilities"/> are configured ids the contract does
/// not have (a typo there means the caller is refused).
/// </summary>
public sealed record CallerDto(
    string ClientId,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> UnknownCapabilities,
    string ResultsTopic,
    IReadOnlyList<string> Actions);

/// <summary>Lists the current <c>Integration:Callers</c> settings (they reload without a restart).</summary>
public sealed class ListCallersQueryHandler(IntegrationAsyncOptions asyncOptions)
{
    public IReadOnlyList<CallerDto> Handle(IntegrationCallerOptions callers)
    {
        ArgumentNullException.ThrowIfNull(callers);
        var known = IntegrationCapabilities.All.ToHashSet(StringComparer.Ordinal);
        return
        [
            .. callers.Callers
                .OrderBy(c => c.Key, StringComparer.Ordinal)
                .Select(c => new CallerDto(
                    c.Key,
                    [.. c.Value.Capabilities.Where(known.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    [.. c.Value.Capabilities.Where(id => !known.Contains(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    asyncOptions.ResultsTopicFor(c.Key),
                    [])),
        ];
    }
}
