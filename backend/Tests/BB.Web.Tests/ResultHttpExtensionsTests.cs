using BB.Domain;
using BB.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BB.Web.Tests;

/// <summary>
/// Error types → HTTP (docs/plans/INTEGRATION-PLAN.md phase I3): Unavailable → 503 with the error id, whatever else failed;
/// Unprocessable → 422 with the field messages; Conflict still wins over Unprocessable; validation stays 400.
/// </summary>
public sealed class ResultHttpExtensionsTests
{
    private static readonly Error Rejected = Error.Unprocessable("Customer.TaxNumber.Rejected", "Unknown tax number.", "TaxNumber");

    [Fact]
    public void Unavailable_is_503_with_its_code_and_error_id()
    {
        var problem = Result.Failure(Error.Validation("X.Invalid", "bad", "X"), Error.Unavailable("Customer.TaxNumber.VerificationUnavailable", "Try later.", "AB12-CD34")).ToProblem();

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.StatusCode);
        Assert.Equal("Try later.", problem.ProblemDetails.Detail);
        Assert.Equal("AB12-CD34", problem.ProblemDetails.Extensions["errorId"]);
        Assert.Equal(["Customer.TaxNumber.VerificationUnavailable"], (string[])problem.ProblemDetails.Extensions["codes"]!);
    }

    [Fact]
    public void Unavailable_without_an_error_id_has_none()
    {
        var problem = Result.Failure(Error.Unavailable("X.Unavailable", "Try later.", null)).ToProblem();

        Assert.False(problem.ProblemDetails.Extensions.ContainsKey("errorId"));
    }

    [Fact]
    public void Unprocessable_is_422_with_the_field_message()
    {
        var problem = Result.Failure(Rejected).ToProblem();

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, problem.StatusCode);
        var details = Assert.IsType<ValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal(["Unknown tax number."], details.Errors["TaxNumber"]);
        Assert.Equal(["Customer.TaxNumber.Rejected"], (string[])details.Extensions["codes"]!);
        Assert.False(details.Extensions.ContainsKey("errorId"));
    }

    [Fact]
    public void Conflict_wins_over_unprocessable_and_validation_stays_400()
    {
        Assert.Equal(StatusCodes.Status409Conflict, Result.Failure(Rejected, Error.Conflict("X.Taken", "taken", "Email")).ToProblem().StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, Result.Failure(Error.Validation("X.Invalid", "bad", "X")).ToProblem().StatusCode);
    }
}
