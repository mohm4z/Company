using BB.Domain;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace BB.Web;

/// <summary>
/// Turns failed <see cref="Result"/>s into RFC 9457 Problem Details, the same way in every service (Constitution 5.5,
/// 5.6): the status follows from the most severe error kind through the one closed table
/// (<see cref="ErrorProblems.HttpStatus"/>), the answer carries <c>codes</c>, <c>details</c> (code, field, params), the
/// first error's message as <c>detail</c>, field messages in <c>errors</c> for 400 / 409 / 422 (which the frontend
/// maps onto form fields), and the logged <c>errorId</c> of a 503.
/// </summary>
public static class ResultHttpExtensions
{
    public static ProblemHttpResult ToProblem(this Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsSuccess)
        {
            throw new InvalidOperationException("A successful result cannot be turned into a problem.");
        }

        return TypedResults.Problem(ErrorProblems.Create(result.Errors));
    }

    /// <summary>The HTTP status of <paramref name="kind"/> (Constitution 5.5).</summary>
    public static int HttpStatusOf(this ErrorType kind) => ErrorProblems.StatusOf(kind);
}
