using Grpc.Core;
using Integration.Application.Features.Invoke;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;

namespace Integration.Api.GrpcServices;

/// <summary>
/// <c>integration.v1.PartyVerification</c> (docs/plans/INTEGRATION-PLAN.md §6, §7): a thin service that hands every call to
/// the shared invoke pipeline. Mapped on the gRPC port only, for service tokens with the <c>integration.invoke</c> scope
/// (Program.cs); which callers may use the capability is <c>Integration:Callers</c>.
/// </summary>
public sealed class PartyVerificationGrpcService(ISyncInvoker invoker) : PartyVerification.PartyVerificationBase
{
    public override async Task<VerifyResponse> Verify(VerifyRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var result = await invoker.InvokeAsync<VerifyRequest, VerifyPartyResult>(
            context.ToSyncCall(IntegrationOperations.PartyVerificationVerify), request, context.CancellationToken);
        var response = new VerifyResponse { Info = result.ToCallInfo() };
        if (result.Value is not null)
        {
            response.Result = result.Value;
        }

        return response;
    }
}
