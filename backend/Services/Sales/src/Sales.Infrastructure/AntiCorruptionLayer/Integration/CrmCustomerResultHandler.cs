using BB.Application.Caching;
using Integration.Contracts.V1;
using Microsoft.Extensions.Logging;
using Platform.Integration.Client;
using Sales.Application.Features.Customers;
using Sales.Domain.Customers;

namespace Sales.Infrastructure.AntiCorruptionLayer.Integration;

/// <summary>
/// Results of <c>crm.upsert-customer</c> (docs/plans/INTEGRATION-PLAN.md §16 flow 2): a success stores the CRM id on the
/// customer (saved by the results consumer with its inbox row); anything else is logged with Integration's error id, and
/// an operator replays the request from Integration's dashboard.
/// </summary>
internal sealed partial class CrmCustomerResultHandler(ICustomerRepository customers, ICacheInvalidator cache, ILogger<CrmCustomerResultHandler> logger)
    : IIntegrationResultHandler<UpsertCustomerResult>
{
    private Guid? _changed;

    public async Task HandleAsync(IntegrationAsyncResult<UpsertCustomerResult> result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Guid.TryParse(result.CorrelationId, out var id))
        {
            NoCustomer(logger, result.RequestId, result.CorrelationId);
            return;
        }

        if (!result.IsSuccess)
        {
            NotUpserted(logger, result.RequestId, id, result.Outcome, result.ErrorId, result.RejectionCode, result.Detail);
            return;
        }

        var customer = await customers.GetByIdAsync(new CustomerId(id), cancellationToken);
        if (customer is null)
        {
            // Deleted since: nothing to link.
            NoCustomer(logger, result.RequestId, result.CorrelationId);
            return;
        }

        if (customer.LinkCrm(result.Value!.CrmCustomerId))
        {
            _changed = id;
        }

        Linked(logger, id, result.Value.CrmCustomerId, result.RequestId);
    }

    public async Task AfterSaveAsync(IntegrationAsyncResult<UpsertCustomerResult> result, CancellationToken cancellationToken)
    {
        if (_changed is { } id)
        {
            await cache.InvalidateAsync(CustomerCache.TagFor(id));
        }
    }

    [LoggerMessage(EventId = 60, Level = LogLevel.Information, Message = "Customer {CustomerId} is CRM customer {CrmCustomerId} (request {RequestId})")]
    private static partial void Linked(ILogger logger, Guid customerId, string crmCustomerId, Guid requestId);

    [LoggerMessage(EventId = 61, Level = LogLevel.Warning, Message = "The CRM upsert of customer {CustomerId} (request {RequestId}) ended {Outcome} (error id {IntegrationErrorId}, code {RejectionCode}): {Detail}. Replay it from Integration's dashboard when the cause is fixed.")]
    private static partial void NotUpserted(ILogger logger, Guid requestId, Guid customerId, AsyncOutcome outcome, string? integrationErrorId, string? rejectionCode, string? detail);

    [LoggerMessage(EventId = 62, Level = LogLevel.Warning, Message = "CRM result {RequestId} names no existing customer ({CorrelationId}); ignored")]
    private static partial void NoCustomer(ILogger logger, Guid requestId, string? correlationId);
}
