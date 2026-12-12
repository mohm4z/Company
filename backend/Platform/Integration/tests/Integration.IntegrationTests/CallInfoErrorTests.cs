using BB.Grpc;
using Grpc.Core;
using Integration.Api.GrpcServices;
using Integration.Application.Features.Invoke;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Errors;

namespace Integration.IntegrationTests;

/// <summary>
/// docs/plans/ERROR-HANDLING-PLAN.md E5 (§14, Integration item): the ITG code of a failed outcome leaves Integration with the
/// reply, in <c>CallInfo.error_status</c> (or the <c>ErrorInfo</c> of <c>PERMISSION_DENIED</c>), with the call's error id.
/// </summary>
public sealed class CallInfoErrorTests
{
    public static TheoryData<CallOutcome, BB.Domain.ErrorCode> Outcomes => new()
    {
        { CallOutcome.Rejected, IntegrationErrorCodes.Call.Rejected },
        { CallOutcome.Invalid, IntegrationErrorCodes.Call.Invalid },
        { CallOutcome.Disabled, IntegrationErrorCodes.Call.Disabled },
        { CallOutcome.NotConfigured, IntegrationErrorCodes.Call.NotConfigured },
        { CallOutcome.Unavailable, IntegrationErrorCodes.Call.Unavailable },
        { CallOutcome.Timeout, IntegrationErrorCodes.Call.Timeout },
    };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void A_failed_outcome_carries_its_ITG_code_and_error_id(CallOutcome outcome, BB.Domain.ErrorCode code)
    {
        var info = Failed(outcome).ToCallInfo();

        Assert.True(info.HasErrorStatus);
        var error = Assert.Single(GrpcErrors.ErrorsOf(info.ErrorStatus, info.ErrorId));
        Assert.Equal((code.Code, code.Kind), (error.Code, error.Type));
        Assert.Equal("AB12-CD34", error.ErrorId);
        if (outcome == CallOutcome.Rejected)
        {
            // The vendor's code is a param only (plan D15).
            Assert.Equal("REG-404", error.Params[CallOutcomeErrors.VendorCodeParam]);
            Assert.DoesNotContain("REG-404", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_success_carries_no_error_status()
    {
        var info = new SyncResult<VerifyPartyResult> { Outcome = CallOutcome.Success, CallId = Guid.NewGuid(), Value = new VerifyPartyResult() }.ToCallInfo();

        Assert.False(info.HasErrorStatus);
    }

    [Fact]
    public void Forbidden_is_permission_denied_with_its_SEC_code_and_the_ids_as_trailers()
    {
        var exception = Assert.Throws<RpcException>(() => Failed(CallOutcome.Forbidden).ToCallInfo());

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        var error = exception.ToError();
        Assert.Equal(IntegrationErrorCodes.Call.Forbidden.Code, error.Code);
        Assert.Equal("AB12-CD34", exception.Trailers.GetValue(IntegrationMetadata.ErrorIdTrailer));
        Assert.Equal("AB12-CD34", error.ErrorId);
    }

    private static SyncResult<VerifyPartyResult> Failed(CallOutcome outcome) => new()
    {
        Outcome = outcome,
        CallId = Guid.NewGuid(),
        ErrorId = "AB12-CD34",
        RejectionCode = outcome == CallOutcome.Rejected ? "REG-404" : null,
        RejectionMessage = outcome == CallOutcome.Rejected ? "Unknown party" : null,
    };
}
