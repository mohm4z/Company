using BB.Domain;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Errors;

namespace Integration.Domain.Calls;

/// <summary>
/// The error of a failed call outcome (docs/plans/ERROR-HANDLING-PLAN.md §8): every <see cref="CallOutcome"/> but
/// <see cref="CallOutcome.Success"/> is one <c>ITG</c> code. The vendor's own code is never ours: it travels as
/// <c>vendorCode</c> in the error's params (plan D15), for support and logs, never as the message; the error id of the
/// log line of the call rides on the error so the user's message and the operator's log meet.
/// </summary>
public static class CallOutcomeErrors
{
    /// <summary>The name of the param that carries the third party's own code of a refusal.</summary>
    public const string VendorCodeParam = "vendorCode";

    /// <summary>The error of <paramref name="outcome"/>; <paramref name="vendorCode"/> is used only for a refusal.</summary>
    public static Error Of(CallOutcome outcome, string? vendorCode = null, string? errorId = null)
    {
        var error = outcome switch
        {
            CallOutcome.Rejected => IntegrationErrorCodes.Call.Rejected.ToError(),
            CallOutcome.Invalid => IntegrationErrorCodes.Call.Invalid.ToError(),
            CallOutcome.Disabled => IntegrationErrorCodes.Call.Disabled.ToError(),
            CallOutcome.NotConfigured => IntegrationErrorCodes.Call.NotConfigured.ToError(),
            CallOutcome.Unavailable => IntegrationErrorCodes.Call.Unavailable.ToError(),
            CallOutcome.Timeout => IntegrationErrorCodes.Call.Timeout.ToError(),
            CallOutcome.Forbidden => IntegrationErrorCodes.Call.Forbidden.ToError(),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "A successful call has no error."),
        };

        if (outcome == CallOutcome.Rejected && !string.IsNullOrWhiteSpace(vendorCode))
        {
            error = error with { Params = new Dictionary<string, object>(StringComparer.Ordinal) { [VendorCodeParam] = vendorCode } };
        }

        return error with { ErrorId = errorId };
    }
}
