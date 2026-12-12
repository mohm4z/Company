using BB.Domain;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Web.Bff.Errors;

/// <summary>
/// The answers of Web.Bff's own endpoints (Constitution 5.6): the one Problem Details shape of
/// <see cref="ErrorProblems"/> with a <c>BFF</c> (<see cref="BffErrorCodes"/>) or platform code. Web.Bff has no
/// <c>BB.Web</c>, so this is its <c>PlatformProblems.Of</c>; an endpoint never builds a problem by hand.
/// </summary>
internal static class BffProblems
{
    public static ProblemHttpResult Of(Error error) => TypedResults.Problem(ErrorProblems.Create(error));

    public static ProblemHttpResult Of(ErrorCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Of(code.ToError());
    }
}
