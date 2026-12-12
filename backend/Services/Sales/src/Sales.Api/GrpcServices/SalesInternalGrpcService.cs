using BB.Grpc;
using BB.Security.ServiceCallers;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Sales.Application.Features.Customers.Queries.GetTaxNumberStatus;
using Sales.Contracts.Internal.V1;
using DomainStatus = Sales.Domain.Customers.TaxNumberStatus;

namespace Sales.Api.GrpcServices;

/// <summary>
/// <c>sales.internal.v1.SalesInternal</c> (docs/plans/INTEGRATION-PLAN.md §5, §16): Sales' internal gRPC API for other
/// services. Mapped on the gRPC port only, for service tokens with the <c>sales.internal</c> scope (Program.cs).
/// </summary>
public sealed class SalesInternalGrpcService(TimeProvider time, GetTaxNumberStatusQueryHandler taxNumberStatus) : SalesInternal.SalesInternalBase
{
    /// <summary>The scope every method of this service requires.</summary>
    public const string Scope = "sales.internal";

    private static readonly string Pod = Environment.MachineName;

    public override Task<PingResponse> Ping(PingRequest request, ServerCallContext context) =>
        Task.FromResult(new PingResponse
        {
            Pod = Pod,
            Caller = context.GetHttpContext().User.FindFirst(ServiceCallerDefaults.ClientIdClaim)?.Value ?? string.Empty,
            ServedAt = Timestamp.FromDateTimeOffset(time.GetUtcNow()),
            Note = request.Note,
        });

    /// <summary>
    /// §16 flow 4: exists + status only. An invalid number → <c>INVALID_ARGUMENT</c> with the Sales error (its code in an
    /// <c>ErrorInfo</c>, docs/plans/ERROR-HANDLING-PLAN.md §7), which the caller reads with <c>exception.ToErrors()</c>.
    /// </summary>
    public override async Task<GetCustomerStatusByTaxNumberResponse> GetCustomerStatusByTaxNumber(
        GetCustomerStatusByTaxNumberRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var result = await taxNumberStatus.Handle(new GetTaxNumberStatusQuery(request.TaxNumber), context.CancellationToken);
        if (result.IsFailure)
        {
            // INVALID_ARGUMENT with the Sales code in an ErrorInfo and the field in a BadRequest (BB.Grpc, plan §7).
            throw result.ToRpcException();
        }

        return new GetCustomerStatusByTaxNumberResponse
        {
            Exists = result.Value.Exists,
            Status = result.Value.Status switch
            {
                DomainStatus.Unverified => TaxNumberStatus.Unverified,
                DomainStatus.Verified => TaxNumberStatus.Verified,
                DomainStatus.Revoked => TaxNumberStatus.Revoked,
                _ => TaxNumberStatus.Unspecified,
            },
        };
    }
}
