using BB.Domain;
using BB.Domain.Errors;
using BB.Grpc;
using Grpc.Core;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Internal;
using Integration.Infrastructure.Inbound.Queries;
using Sales.Contracts.Internal.V1;

namespace Integration.Application.Tests;

/// <summary>
/// docs/plans/ERROR-HANDLING-PLAN.md E5: Sales' refusal reaches the partner query with Sales' own message (a tax number
/// it refuses is the partner's invalid input); anything else is transient, with the code and error id BB.Grpc read.
/// </summary>
public sealed class SalesCustomerDirectoryTests
{
    // A Validation error as Sales sends one for a bad tax number (Integration never references Sales.Domain, so a test-only
    // definition borrows a platform code).
    private static readonly ErrorCode TaxNumberInvalid = new(
        PlatformErrorCodes.Request.Malformed.Code, "Customer.TaxNumber.Invalid", ErrorType.Validation, "TaxNumber", "The tax number is not valid.");

    [Fact]
    public async Task A_tax_number_Sales_refuses_is_invalid_input_with_Sales_message()
    {
        var answer = await Query(Result.Failure(TaxNumberInvalid.ToError()).ToRpcException());

        Assert.Equal(ConnectorResultKind.Invalid, answer.Kind);
        Assert.Equal("tax_number: The tax number is not valid.", answer.Message);
    }

    [Fact]
    public async Task An_unexpected_failure_of_Sales_is_transient_with_its_code_and_error_id()
    {
        var answer = await Query(Result.Failure(PlatformErrorCodes.Unexpected.ToError() with { ErrorId = "AB12-CD34" }).ToRpcException());

        Assert.Equal(ConnectorResultKind.TransientFailure, answer.Kind);
        Assert.Contains(PlatformErrorCodes.Unexpected.Code, answer.Message, StringComparison.Ordinal);
        Assert.Contains("AB12-CD34", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sales_not_answering_is_transient_dependency_unavailable()
    {
        var trailers = new Metadata { { GrpcErrors.ErrorIdTrailer, "TR41-LER0" } };

        var answer = await Query(new RpcException(new Status(StatusCode.Unavailable, "no pod"), trailers));

        Assert.Equal(ConnectorResultKind.TransientFailure, answer.Kind);
        Assert.Contains(PlatformErrorCodes.Dependency.Unavailable.Code, answer.Message, StringComparison.Ordinal);
        Assert.Contains("TR41-LER0", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_service_token_is_permanent()
    {
        var answer = await Query(new RpcException(new Status(StatusCode.PermissionDenied, "scope")));

        Assert.Equal(ConnectorResultKind.PermanentFailure, answer.Kind);
    }

    private static Task<ConnectorResult<CustomerTaxNumberStatus>> Query(RpcException failure) =>
        new SalesCustomerDirectory(new FailingSales(failure)).GetStatusByTaxNumberAsync("300123456700003", deadline: null, CancellationToken.None);

    private sealed class FailingSales(RpcException failure) : SalesInternal.SalesInternalClient
    {
        public override AsyncUnaryCall<GetCustomerStatusByTaxNumberResponse> GetCustomerStatusByTaxNumberAsync(
            GetCustomerStatusByTaxNumberRequest request, CallOptions options) =>
            new(Task.FromException<GetCustomerStatusByTaxNumberResponse>(failure), Task.FromResult(new Metadata()), () => failure.Status, () => failure.Trailers, () => { });
    }
}
