using BB.Domain;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Errors;

namespace Integration.Domain.Tests;

/// <summary>docs/plans/ERROR-HANDLING-PLAN.md §8: every failed call outcome is one ITG code; the vendor's code is only a param.</summary>
public sealed class CallOutcomeErrorsTests
{
    public static TheoryData<CallOutcome, ErrorCode, ErrorType> Table => new()
    {
        { CallOutcome.Rejected, IntegrationErrorCodes.Call.Rejected, ErrorType.Unprocessable },
        { CallOutcome.Invalid, IntegrationErrorCodes.Call.Invalid, ErrorType.Validation },
        { CallOutcome.Disabled, IntegrationErrorCodes.Call.Disabled, ErrorType.Unavailable },
        { CallOutcome.NotConfigured, IntegrationErrorCodes.Call.NotConfigured, ErrorType.Unavailable },
        { CallOutcome.Unavailable, IntegrationErrorCodes.Call.Unavailable, ErrorType.Unavailable },
        { CallOutcome.Timeout, IntegrationErrorCodes.Call.Timeout, ErrorType.Unavailable },
        { CallOutcome.Forbidden, IntegrationErrorCodes.Call.Forbidden, ErrorType.Forbidden },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Each_outcome_is_its_code_and_kind_with_the_error_id(CallOutcome outcome, ErrorCode code, ErrorType kind)
    {
        var error = CallOutcomeErrors.Of(outcome, "REG-404", "AB12-CD34");

        Assert.Equal((code.Code, kind, "AB12-CD34"), (error.Code, error.Type, error.ErrorId));
        Assert.Equal(code.Message, error.Message);
        // The vendor's code travels only with a refusal, and only as a param (plan D15), never in the message.
        Assert.Equal(outcome == CallOutcome.Rejected, error.Params.ContainsKey(CallOutcomeErrors.VendorCodeParam));
        Assert.DoesNotContain("REG-404", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_carries_the_vendor_code()
    {
        var error = CallOutcomeErrors.Of(CallOutcome.Rejected, "REG-404");

        Assert.Equal("REG-404", error.Params[CallOutcomeErrors.VendorCodeParam]);
        Assert.Empty(CallOutcomeErrors.Of(CallOutcome.Rejected).Params);
    }

    [Fact]
    public void A_success_has_no_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CallOutcomeErrors.Of(CallOutcome.Success));

    [Fact]
    public void Every_failed_outcome_is_in_the_table() =>
        Assert.Equal(
            Enum.GetValues<CallOutcome>().Where(outcome => outcome != CallOutcome.Success).Order(),
            Table.Select(row => (CallOutcome)row[0]).Order());
}
