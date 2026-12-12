namespace Integration.Connectors.Abstractions.Handlers;

/// <summary>
/// Answers a partner's query (docs/plans/INTEGRATION-PLAN.md D15, §9) by calling the owning service's internal gRPC API with
/// the Gateway's service token, and maps the answer to the partner's contract.
/// </summary>
public interface IInboundQueryHandler
{
    Task<ConnectorResult<object>> HandleAsync(
        string queryName, IReadOnlyDictionary<string, string> parameters, ConnectorContext context, CancellationToken cancellationToken);
}
