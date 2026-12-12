using BB.Domain;
using BB.Domain.Errors;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Platform.Integration.Client;

/// <summary>
/// The answer of a caller that just passes a failed capability call on (docs/plans/INTEGRATION-PLAN.md §7 table,
/// docs/plans/ERROR-HANDLING-PLAN.md §5, §8): the one Problem Details shape (<see cref="ErrorProblems"/>) with a platform
/// code, because this package cannot name Integration's own <c>ITG</c> codes (it references only
/// <c>Integration.Contracts</c>): Rejected → 422 <c>INT-PLT-0002</c> with the vendor's code as <c>vendorCode</c> in
/// <c>params</c> (never the message); Disabled / NotConfigured / Unavailable / Timeout → 503 <c>INT-PLT-0001</c> (no 504:
/// a dependency's timeout is unavailable, plan §5); Invalid and Forbidden → 500 <c>SYS-PLT-0001</c> (a bug or a
/// configuration error of the caller). Every answer carries Integration's <c>errorId</c> of the call. <c>outcome</c> and <c>callId</c> are extensions. A caller whose user needs a specific message maps
/// the outcome to a code of its own catalog instead (Sales: <c>Customer.TaxNumber.*</c>).
/// </summary>
public static class IntegrationResultHttpExtensions
{
    public static ProblemHttpResult ToProblem<T>(this IntegrationResult<T> result)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsSuccess)
        {
            throw new InvalidOperationException("A successful result cannot be turned into a problem.");
        }

        var error = result.Outcome switch
        {
            IntegrationOutcome.Rejected => Rejected(result.Rejection?.Code),
            IntegrationOutcome.Timeout or IntegrationOutcome.Disabled or IntegrationOutcome.NotConfigured or IntegrationOutcome.Unavailable =>
                PlatformErrorCodes.Dependency.Unavailable.ToError() with { ErrorId = result.ErrorId },
            _ => PlatformErrorCodes.Unexpected.ToError(),
        };
        if (result.Outcome == IntegrationOutcome.Timeout && result.OutcomeUnknown)
        {
            error = error with { Message = "The third party did not answer in time. It may still have applied the change: check before you try again." };
        }

        var problem = ErrorProblems.Create(error);
        problem.Extensions["outcome"] = result.Outcome.ToString();
        if (result.ErrorId is { } errorId)
        {
            problem.Extensions[ErrorProblems.ErrorIdMember] = errorId;
        }

        if (result.CallId is { } callId)
        {
            problem.Extensions["callId"] = callId;
        }

        return TypedResults.Problem(problem);
    }

    private static Error Rejected(string? vendorCode)
    {
        var error = PlatformErrorCodes.Dependency.Rejected.ToError();
        return string.IsNullOrWhiteSpace(vendorCode)
            ? error
            : error with { Params = new Dictionary<string, object>(StringComparer.Ordinal) { ["vendorCode"] = vendorCode } };
    }
}
