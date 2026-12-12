using BB.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace BB.Web;

/// <summary>
/// Turns failed <see cref="Result"/>s into RFC 7807 responses, the same way in every service:
/// Unavailable → 503 (with <c>errorId</c>), NotFound → 404, Conflict → 409, Unprocessable → 422, Validation → 400.
/// Field errors go in <c>errors</c> keyed by <see cref="Error.Field"/> (ValidationProblemDetails shape), which the
/// frontend maps onto form fields; <c>codes</c> lists the error codes.
/// </summary>
public static class ResultHttpExtensions
{
    public static ProblemHttpResult ToProblem(this Result result)
    {
        if (result.IsSuccess)
        {
            throw new InvalidOperationException("A successful result cannot be turned into a problem.");
        }

        // A dependency did not answer: nothing else matters, the user can only try again later.
        var unavailable = result.Errors.FirstOrDefault(e => e.Type == ErrorType.Unavailable);
        if (unavailable is not null)
        {
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Service unavailable",
                Detail = unavailable.Message,
                Extensions = { ["codes"] = new[] { unavailable.Code } },
            };
            if (unavailable.ErrorId is { } errorId)
            {
                problem.Extensions["errorId"] = errorId;
            }

            return TypedResults.Problem(problem);
        }

        var notFound = result.Errors.FirstOrDefault(e => e.Type == ErrorType.NotFound);
        if (notFound is not null)
        {
            return TypedResults.Problem(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Not found",
                Detail = notFound.Message,
                Extensions = { ["codes"] = new[] { notFound.Code } },
            });
        }

        var isConflict = result.Errors.Any(e => e.Type == ErrorType.Conflict);
        var isUnprocessable = !isConflict && result.Errors.Any(e => e.Type == ErrorType.Unprocessable);
        var errors = result.Errors
            .GroupBy(e => e.Field ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Message).ToArray());

        return TypedResults.Problem(new ValidationProblemDetails(errors)
        {
            Status = isConflict ? StatusCodes.Status409Conflict
                : isUnprocessable ? StatusCodes.Status422UnprocessableEntity
                : StatusCodes.Status400BadRequest,
            Title = isConflict ? "Conflict"
                : isUnprocessable ? "The request was refused."
                : "One or more validation errors occurred.",
            Extensions = { ["codes"] = result.Errors.Select(e => e.Code).ToArray() },
        });
    }
}
