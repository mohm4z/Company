using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Platform.Integration.Client;

/// <summary>
/// RFC 7807 for a caller that just passes a failed capability call on (docs/plans/INTEGRATION-PLAN.md §7 table): Rejected →
/// 422, Disabled / NotConfigured / Unavailable → 503, Timeout → 504, Invalid and Forbidden → 500 (a bug or a
/// configuration error of the caller). <c>errorId</c>, <c>callId</c>, <c>outcome</c> and <c>codes</c> are extensions.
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

        var (status, title, detail) = result.Outcome switch
        {
            IntegrationOutcome.Rejected => (StatusCodes.Status422UnprocessableEntity, "Refused by the third party.", result.Rejection?.Message),
            IntegrationOutcome.Timeout => (StatusCodes.Status504GatewayTimeout, "The third party did not answer in time.",
                result.OutcomeUnknown ? "It may still have applied the change: check before you try again." : "Try again later."),
            IntegrationOutcome.Disabled or IntegrationOutcome.NotConfigured or IntegrationOutcome.Unavailable =>
                (StatusCodes.Status503ServiceUnavailable, "The third party is unavailable.", "Try again later."),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred.", (string?)null),
        };
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Extensions =
            {
                ["outcome"] = result.Outcome.ToString(),
                ["codes"] = new[] { result.Rejection?.Code is { Length: > 0 } code ? code : "Integration." + result.Outcome },
            },
        };
        if (result.ErrorId is { } errorId)
        {
            problem.Extensions["errorId"] = errorId;
        }

        if (result.CallId is { } callId)
        {
            problem.Extensions["callId"] = callId;
        }

        return TypedResults.Problem(problem);
    }
}
