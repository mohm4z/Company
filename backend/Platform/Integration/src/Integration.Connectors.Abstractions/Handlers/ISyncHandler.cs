namespace Integration.Connectors.Abstractions.Handlers;

/// <summary>
/// Runs one sync operation for one vendor (docs/plans/INTEGRATION-PLAN.md §6, §7). The request and response are the
/// capability's contract messages; the handler maps them to and from the vendor's API through
/// <see cref="ConnectorContext.Http"/>. Registered with <c>ConnectorServices.AddSyncHandler</c>.
/// </summary>
public interface ISyncHandler<in TRequest, TResponse>
{
    Task<ConnectorResult<TResponse>> HandleAsync(TRequest request, ConnectorContext context, CancellationToken cancellationToken);
}
