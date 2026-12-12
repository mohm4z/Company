using BB.Domain;
using BB.Domain.Errors;
using BB.Observability.Errors;
using Integration.Api.Http;
using Integration.Domain.Errors;
using Integration.Infrastructure.Inbound;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Integration.IntegrationTests;

/// <summary>
/// docs/plans/ERROR-HANDLING-PLAN.md phase E4: the management API's precondition answers are the platform's (412 / 428 /
/// 400 with their PLT codes, the SPA keys on 412), and the partner gateway answers one generic ITG code per status with no
/// internal reason (Constitution 6.1).
/// </summary>
public sealed class ErrorAnswerTests
{
    [Fact]
    public void A_stale_version_is_412_and_a_missing_one_428()
    {
        Assert.Equal((412, PlatformErrorCodes.Precondition.Failed.Code), Of(Result.Failure(PlatformErrorCodes.Concurrency.Conflict.ToError()).ToHttpProblem()));
        Assert.Equal((428, PlatformErrorCodes.Precondition.Required.Code), Of(Result.Failure(PlatformErrorCodes.Concurrency.VersionRequired.ToError()).ToHttpProblem()));
        Assert.Equal((428, PlatformErrorCodes.Precondition.Required.Code), Of(Preconditions.IfMatchRequired()));
        Assert.Equal((404, IntegrationErrorCodes.Connection.NotFound.Code), Of(Result.Failure(IntegrationErrorCodes.Connection.NotFound.ToError()).ToHttpProblem()));
    }

    [Theory]
    [InlineData("\"3\"", 3L)]
    [InlineData("W/\"7\"", 7L)]
    [InlineData("", null)]
    public void If_match_is_read(string header, long? version)
    {
        var (read, problem) = Preconditions.ReadIfMatch(Request(header));

        Assert.Equal(version, read);
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("\"three\"")]
    [InlineData("\"0\"")]
    public void A_bad_if_match_is_400_with_its_platform_code(string header)
    {
        var (read, problem) = Preconditions.ReadIfMatch(Request(header));

        Assert.Null(read);
        Assert.Equal((400, PlatformErrorCodes.Precondition.Invalid.Code), Of(problem!));
    }

    public static TheoryData<string, int, string> GatewayAnswers => new()
    {
        { "401", 401, IntegrationErrorCodes.Gateway.Authentication.Failed.Code },
        { "403", 403, IntegrationErrorCodes.Gateway.Query.NotAllowed.Code },
        { "429", 429, IntegrationErrorCodes.Gateway.RateLimit.Exceeded.Code },
        { "413", 413, IntegrationErrorCodes.Gateway.Body.TooLarge.Code },
        { "414", 414, IntegrationErrorCodes.Gateway.Query.TooLong.Code },
        { "400", 400, IntegrationErrorCodes.Gateway.Request.Invalid.Code },
        { "422", 422, IntegrationErrorCodes.Gateway.Query.Refused.Code },
        { "503", 503, IntegrationErrorCodes.Gateway.Answer.Unavailable.Code },
    };

    [Theory]
    [MemberData(nameof(GatewayAnswers))]
    public void The_gateway_answers_one_generic_code_per_status(string answer, int status, string code)
    {
        var response = new DefaultHttpContext().Response;
        var result = answer switch
        {
            "401" => GatewayProblems.AuthenticationFailed(),
            "403" => GatewayProblems.QueryNotAllowed(),
            "429" => GatewayProblems.TooManyRequests(response, TimeSpan.FromSeconds(1.2)),
            "413" => GatewayProblems.BodyTooLarge(262_144),
            "414" => GatewayProblems.QueryTooLong(2048),
            "400" => GatewayProblems.Invalid("The body must be UTF-8 text."),
            "422" => GatewayProblems.QueryRefused("NOT-ALLOWED-NOW", "Not now.", "AB12-CD34"),
            _ => GatewayProblems.AnswerUnavailable("AB12-CD34"),
        };

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal((status, code), Of(problem));
        Assert.Equal(ErrorProblems.TitleOf(status), problem.ProblemDetails.Title);
        if (status == 429)
        {
            Assert.Equal("2", response.Headers.RetryAfter.ToString());
        }
    }

    [Fact]
    public void Authentication_refusals_say_nothing_about_the_reason()
    {
        var problem = (ProblemHttpResult)GatewayProblems.AuthenticationFailed();

        Assert.Equal(IntegrationErrorCodes.Gateway.Authentication.Failed.Message, problem.ProblemDetails.Detail);
        Assert.DoesNotContain(ErrorProblems.ErrorIdMember, problem.ProblemDetails.Extensions.Keys);
    }

    [Fact]
    public void A_refused_query_carries_the_connector_code_as_vendor_code_and_the_error_id()
    {
        var problem = (ProblemHttpResult)GatewayProblems.QueryRefused("NOT-ALLOWED-NOW", "Not now.", "AB12-CD34");

        var detail = Assert.Single((IEnumerable<ErrorDetail>)problem.ProblemDetails.Extensions[ErrorProblems.DetailsMember]!);
        Assert.Equal("NOT-ALLOWED-NOW", detail.Params!["vendorCode"]);
        Assert.Equal("Not now.", problem.ProblemDetails.Detail);
        Assert.Equal("AB12-CD34", problem.ProblemDetails.Extensions[ErrorProblems.ErrorIdMember]);
        Assert.Equal("AB12-CD34", ((ProblemHttpResult)GatewayProblems.AnswerUnavailable("AB12-CD34")).ProblemDetails.Extensions[ErrorProblems.ErrorIdMember]);
    }

    private static HttpRequest Request(string ifMatch)
    {
        var context = new DefaultHttpContext();
        if (ifMatch.Length > 0)
        {
            context.Request.Headers.IfMatch = ifMatch;
        }

        return context.Request;
    }

    private static (int Status, string Code) Of(ProblemHttpResult problem) =>
        (problem.StatusCode, Assert.Single((IEnumerable<string>)problem.ProblemDetails.Extensions[ErrorProblems.CodesMember]!));
}
