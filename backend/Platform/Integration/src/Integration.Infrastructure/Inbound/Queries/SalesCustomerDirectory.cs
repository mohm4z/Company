using BB.Domain;
using BB.Grpc;
using BB.Security.ServiceTokens;
using Grpc.Core;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Internal;
using Sales.Contracts.Internal.V1;

namespace Integration.Infrastructure.Inbound.Queries;

/// <summary>
/// <see cref="ICustomerDirectory"/> over Sales' internal gRPC API (docs/plans/INTEGRATION-PLAN.md D15, §9 "Query"):
/// <c>sales.internal.v1.SalesInternal/GetCustomerStatusByTaxNumber</c> through BB.Grpc (target <c>sales</c>,
/// <c>dns:///</c> round-robin over every Sales pod, the Gateway's service token with the scope <c>sales.internal</c>).
/// The partner's deadline goes with the call, so Sales stops working on it when the partner's budget is spent.
/// </summary>
internal sealed class SalesCustomerDirectory(SalesInternal.SalesInternalClient sales) : ICustomerDirectory
{
    /// <summary>BB.Grpc target: settings in <c>Grpc:Clients:sales</c>.</summary>
    public const string Target = "sales";
    public const string Audience = "sales";
    public const string Scope = "sales.internal";

    public async Task<ConnectorResult<CustomerTaxNumberStatus>> GetStatusByTaxNumberAsync(
        string taxNumber, DateTimeOffset? deadline, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await sales.GetCustomerStatusByTaxNumberAsync(
                new GetCustomerStatusByTaxNumberRequest { TaxNumber = taxNumber },
                deadline: deadline?.UtcDateTime,
                cancellationToken: cancellationToken);
            return ConnectorResult<CustomerTaxNumberStatus>.Success(new CustomerTaxNumberStatus(
                reply.Exists,
                reply.Exists
                    ? reply.Status switch
                    {
                        TaxNumberStatus.Verified => CustomerTaxNumberState.Verified,
                        TaxNumberStatus.Revoked => CustomerTaxNumberState.Revoked,
                        TaxNumberStatus.Unverified => CustomerTaxNumberState.Unverified,
                        _ => null,
                    }
                    : null));
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The query was cancelled.", exception, cancellationToken);
        }
        catch (RpcException exception) when (exception.StatusCode is StatusCode.PermissionDenied or StatusCode.Unauthenticated)
        {
            return ConnectorResult<CustomerTaxNumberStatus>.PermanentFailure(
                $"Sales refused the Gateway's service token ({exception.StatusCode}); check the machine client's scope '{Scope}'.");
        }
        catch (RpcException exception)
        {
            // Sales' own error (its code in an ErrorInfo) or the transport's, with the error id BB.Grpc logged (plan §7).
            var error = exception.ToError();
            return error.Type == ErrorType.Validation || exception.StatusCode == StatusCode.InvalidArgument
                ? ConnectorResult<CustomerTaxNumberStatus>.Invalid("tax_number: " + (error.Type == ErrorType.Validation ? error.Message : exception.Status.Detail))
                : ConnectorResult<CustomerTaxNumberStatus>.TransientFailure($"Sales did not answer: {exception.StatusCode} ({error.Code}, error id {error.ErrorId}).");
        }
        catch (ServiceTokenException)
        {
            return ConnectorResult<CustomerTaxNumberStatus>.TransientFailure("No service token for Sales (Identity unreachable).");
        }
    }
}

/// <summary>Outside the Gateway nothing may call Sales for a partner: Integration.Api and Worker register this one.</summary>
internal sealed class NoCustomerDirectory : ICustomerDirectory
{
    public Task<ConnectorResult<CustomerTaxNumberStatus>> GetStatusByTaxNumberAsync(string taxNumber, DateTimeOffset? deadline, CancellationToken cancellationToken) =>
        Task.FromResult(ConnectorResult<CustomerTaxNumberStatus>.PermanentFailure("Partner queries are answered by Integration.Gateway only."));
}
