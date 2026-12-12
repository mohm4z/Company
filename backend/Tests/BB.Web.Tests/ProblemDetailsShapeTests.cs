using System.Text.Json;
using BB.Domain;
using BB.Domain.Errors;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace BB.Web.Tests;

/// <summary>
/// The one Problem Details answer (Constitution 5.5, 5.6; docs/plans/ERROR-HANDLING-PLAN.md §5, §6, phase E2): every kind
/// has its status, the most severe kind decides, and every answer carries <c>codes</c>, <c>details</c> (code, field,
/// params), a <c>detail</c> and the fixed <c>type</c> / <c>title</c> of its status.
/// </summary>
public sealed class ProblemDetailsShapeTests
{
    /// <summary>
    /// A test-only definition with placeholders, as the catalogs generate them (the platform catalog has none with params);
    /// it borrows a platform code so no code is typed here (Constitution 5.4).
    /// </summary>
    private static readonly ErrorCode TooLong = new(PlatformErrorCodes.Precondition.Invalid.Code, "Customer.Name.TooLong", ErrorType.Validation, "Name",
        "Name can be at most {max} characters.", ["max"]);

    /// <summary>A test-only definition of any kind (the platform catalog has no <c>UriTooLong</c> code).</summary>
    private static Error OfKind(ErrorType kind, string message = "Message of the kind.") =>
        new ErrorCode(PlatformErrorCodes.Unexpected.Code, "Test.Kind", kind, null, message).ToError();

    public static TheoryData<ErrorType> Kinds => [.. Enum.GetValues<ErrorType>()];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_kind_answers_its_status_with_its_code_title_and_type(ErrorType kind)
    {
        var error = OfKind(kind);

        var problem = Result.Failure(error).ToProblem();

        Assert.Equal(ErrorProblems.HttpStatus[kind], problem.StatusCode);
        Assert.Equal(kind.HttpStatusOf(), problem.StatusCode);
        Assert.Equal([PlatformErrorCodes.Unexpected.Code], Codes(problem));
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, Assert.Single(Details(problem)).Code);
        Assert.Equal(ErrorProblems.TitleOf(problem.StatusCode), problem.ProblemDetails.Title);
        Assert.Equal(ErrorProblems.TypeOf(problem.StatusCode), problem.ProblemDetails.Type);
        Assert.NotNull(problem.ProblemDetails.Title);
        Assert.StartsWith("https://tools.ietf.org/html/rfc", problem.ProblemDetails.Type, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(problem.ProblemDetails.Detail));
    }

    [Fact]
    public void The_status_table_has_one_row_per_kind_and_every_kind_has_a_severity()
    {
        Assert.Equal(Enum.GetValues<ErrorType>().Order(), ErrorProblems.HttpStatus.Keys.Order());
        Assert.Equal(Enum.GetValues<ErrorType>().Order(), ErrorProblems.Severity.Order());
    }

    [Fact]
    public void The_most_severe_kind_decides_and_forbidden_comes_before_not_found()
    {
        var invalid = PlatformErrorCodes.Request.Malformed.ToError();
        var conflict = PlatformErrorCodes.Concurrency.Conflict.ToError();
        var notFound = PlatformErrorCodes.Route.NotFound.ToError();
        var forbidden = PlatformErrorCodes.Permission.Denied.ToError();
        var unavailable = PlatformErrorCodes.Dependency.Unavailable.ToError() with { ErrorId = "AB12-CD34" };
        var unexpected = PlatformErrorCodes.Unexpected.ToError();

        Assert.Equal(409, Result.Failure(invalid, conflict).ToProblem().StatusCode);
        Assert.Equal(404, Result.Failure(invalid, conflict, notFound).ToProblem().StatusCode);
        Assert.Equal(403, Result.Failure(notFound, forbidden, conflict).ToProblem().StatusCode);
        Assert.Equal(503, Result.Failure(forbidden, unavailable).ToProblem().StatusCode);
        Assert.Equal(500, Result.Failure(unavailable, unexpected).ToProblem().StatusCode);
    }

    [Fact]
    public void A_form_answer_keeps_every_error_with_its_field_message_code_and_params()
    {
        var tooLong = TooLong.ToError(("max", 200));
        var version = PlatformErrorCodes.Concurrency.VersionRequired.ToError();
        var stale = PlatformErrorCodes.Concurrency.Conflict.ToError();

        var problem = Result.Failure(tooLong, version, stale).ToProblem();

        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Equal("Conflict", problem.ProblemDetails.Title);
        // detail: the first error of the deciding kind.
        Assert.Equal(stale.Message, problem.ProblemDetails.Detail);
        Assert.Equal([tooLong.Code, version.Code, stale.Code], Codes(problem));
        var details = Details(problem);
        Assert.Equal(new ErrorDetail(tooLong.Code, "Name", tooLong.Params), details[0], DetailComparer.Instance);
        Assert.Equal(new ErrorDetail(version.Code, "Version", null), details[1], DetailComparer.Instance);
        Assert.Equal(new ErrorDetail(stale.Code, null, null), details[2], DetailComparer.Instance);
        var errors = Assert.IsType<ValidationProblemDetails>(problem.ProblemDetails).Errors;
        Assert.Equal(["Name can be at most 200 characters."], errors["Name"]);
        Assert.Equal([version.Message], errors["Version"]);
        Assert.Equal([stale.Message], errors[string.Empty]);
    }

    [Fact]
    public void Other_statuses_keep_only_the_errors_of_their_kind_and_no_field_messages()
    {
        var problem = Result.Failure(TooLong.ToError(("max", 200)), PlatformErrorCodes.Permission.Denied.ToError()).ToProblem();

        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.IsNotType<ValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal([PlatformErrorCodes.Permission.Denied.Code], Codes(problem));
        Assert.Equal(PlatformErrorCodes.Permission.Denied.Message, problem.ProblemDetails.Detail);
    }

    [Fact]
    public void A_503_carries_the_logged_error_id_and_a_500_never_the_message_of_its_error()
    {
        var unavailable = Result.Failure(PlatformErrorCodes.Dependency.Unavailable.ToError() with { ErrorId = "AB12-CD34" }).ToProblem();
        var unexpected = Result.Failure(PlatformErrorCodes.Unexpected.ToError()).ToProblem();

        Assert.Equal("AB12-CD34", unavailable.ProblemDetails.Extensions[ErrorProblems.ErrorIdMember]);
        Assert.Equal(ErrorProblems.UnexpectedDetail, unexpected.ProblemDetails.Detail);
        Assert.Equal("Internal Server Error", unexpected.ProblemDetails.Title);
    }

    [Fact]
    public void Details_are_written_with_camel_case_members_and_without_empty_ones()
    {
        var problem = Result.Failure(TooLong.ToError(("max", 200)), PlatformErrorCodes.Request.Malformed.ToError()).ToProblem();

        var json = JsonSerializer.SerializeToElement(problem.ProblemDetails.Extensions[ErrorProblems.DetailsMember], new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(
            $$$"""[{"code":"{{{TooLong.Code}}}","field":"Name","params":{"max":200}},{"code":"{{{PlatformErrorCodes.Request.Malformed.Code}}}"}]""",
            json.GetRawText());
    }

    [Fact]
    public void Platform_problems_answer_their_platform_code_with_its_status()
    {
        var response = new DefaultHttpContext().Response;
        (ProblemHttpResult Problem, ErrorCode Code)[] answers =
        [
            (PlatformProblems.IdempotencyKeyRequired(), PlatformErrorCodes.Idempotency.KeyRequired),
            (PlatformProblems.IdempotencyKeyInvalid(), PlatformErrorCodes.Idempotency.KeyInvalid),
            (PlatformProblems.IdempotencyKeyReused(), PlatformErrorCodes.Idempotency.KeyReused),
            (PlatformProblems.IdempotencyInProgress(response), PlatformErrorCodes.Idempotency.InProgress),
            (PlatformProblems.PreconditionRequired(), PlatformErrorCodes.Precondition.Required),
            (PlatformProblems.PreconditionFailed(), PlatformErrorCodes.Precondition.Failed),
            (PlatformProblems.PreconditionInvalid(), PlatformErrorCodes.Precondition.Invalid),
            (PlatformProblems.TooManyRequests(response, TimeSpan.FromSeconds(2.5)), PlatformErrorCodes.RateLimit.Exceeded),
            (PlatformProblems.AuthenticationRequired(), PlatformErrorCodes.Authentication.Required),
            (PlatformProblems.PermissionDenied(), PlatformErrorCodes.Permission.Denied),
        ];

        foreach (var (problem, code) in answers)
        {
            Assert.Equal(ErrorProblems.StatusOf(code.Kind), problem.StatusCode);
            Assert.Equal([code.Code], Codes(problem));
            Assert.Equal(code.Message, problem.ProblemDetails.Detail);
        }

        Assert.Equal(422, PlatformProblems.IdempotencyKeyReused().StatusCode);
        Assert.Equal(409, PlatformProblems.IdempotencyInProgress(response).StatusCode);
        Assert.Equal("1", response.Headers.RetryAfter.ToString());
        PlatformProblems.TooManyRequests(response, TimeSpan.FromSeconds(2.5));
        Assert.Equal("3", response.Headers.RetryAfter.ToString());
    }

    private static string[] Codes(ProblemHttpResult problem) => (string[])problem.ProblemDetails.Extensions[ErrorProblems.CodesMember]!;

    private static ErrorDetail[] Details(ProblemHttpResult problem) => (ErrorDetail[])problem.ProblemDetails.Extensions[ErrorProblems.DetailsMember]!;

    private sealed class DetailComparer : IEqualityComparer<ErrorDetail>
    {
        public static readonly DetailComparer Instance = new();

        public bool Equals(ErrorDetail? x, ErrorDetail? y) =>
            x is not null && y is not null && x.Code == y.Code && x.Field == y.Field
            && (x.Params?.Count ?? 0) == (y.Params?.Count ?? 0)
            && (x.Params ?? new Dictionary<string, object>()).All(p => y.Params!.TryGetValue(p.Key, out var v) && Equals(p.Value, v));

        public int GetHashCode(ErrorDetail obj) => obj.Code.GetHashCode(StringComparison.Ordinal);
    }
}
