using BB.Domain;
using BB.Domain.Errors;
using BB.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BB.Web.Tests;

/// <summary>
/// Error types → HTTP (docs/plans/INTEGRATION-PLAN.md phase I3): Unavailable → 503 with the error id, whatever else failed;
/// Unprocessable → 422 with the field messages; Conflict still wins over Unprocessable; validation stays 400. The errors
/// are made from platform definitions (plan E4: no string factories).
/// </summary>
public sealed class ResultHttpExtensionsTests
{
    private static readonly Error Rejected = PlatformErrorCodes.Dependency.Rejected.ToError("TaxNumber");

    private static readonly Error Invalid = PlatformErrorCodes.Request.Malformed.ToError("X");

    [Fact]
    public void Unavailable_is_503_with_its_code_and_error_id()
    {
        var unavailable = PlatformErrorCodes.Dependency.Unavailable.ToError() with { ErrorId = "AB12-CD34" };

        var problem = Result.Failure(Invalid, unavailable).ToProblem();

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.StatusCode);
        Assert.Equal(unavailable.Message, problem.ProblemDetails.Detail);
        Assert.Equal("AB12-CD34", problem.ProblemDetails.Extensions["errorId"]);
        Assert.Equal([PlatformErrorCodes.Dependency.Unavailable.Code], (string[])problem.ProblemDetails.Extensions["codes"]!);
    }

    [Fact]
    public void Unavailable_without_an_error_id_has_none()
    {
        var problem = Result.Failure(PlatformErrorCodes.Dependency.Unavailable.ToError()).ToProblem();

        Assert.False(problem.ProblemDetails.Extensions.ContainsKey("errorId"));
    }

    [Fact]
    public void Unprocessable_is_422_with_the_field_message()
    {
        var problem = Result.Failure(Rejected).ToProblem();

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, problem.StatusCode);
        var details = Assert.IsType<ValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal([Rejected.Message], details.Errors["TaxNumber"]);
        Assert.Equal([PlatformErrorCodes.Dependency.Rejected.Code], (string[])details.Extensions["codes"]!);
        Assert.False(details.Extensions.ContainsKey("errorId"));
    }

    [Fact]
    public void Conflict_wins_over_unprocessable_and_validation_stays_400()
    {
        Assert.Equal(StatusCodes.Status409Conflict, Result.Failure(Rejected, PlatformErrorCodes.Concurrency.Conflict.ToError("Email")).ToProblem().StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, Result.Failure(Invalid).ToProblem().StatusCode);
    }
}
