using BB.Domain;
using BB.Observability.Errors;
using Integration.Domain.Errors;
using Microsoft.AspNetCore.Http;

namespace Integration.Infrastructure.Inbound;

/// <summary>
/// The answers of the partner gateway (<see cref="PartnerWebhookEndpoints"/>, <see cref="Queries.PartnerQueryEndpoints"/>):
/// the one Problem Details shape of <see cref="ErrorProblems"/> (Constitution 5.6) with one generic <c>ITG</c> code per
/// status (<see cref="IntegrationErrorCodes.Gateway"/>), so a partner never learns our internal reason (Constitution 6.1:
/// every authentication refusal is the same 401; the reason is only logged). Integration.Gateway has no <c>BB.Web</c>, so
/// this is its <c>PlatformProblems.Of</c>; an endpoint never builds a problem by hand.
/// </summary>
internal static class GatewayProblems
{
    /// <summary>401: the request could not be authenticated, whatever the reason (key, timestamp, signature, address).</summary>
    public static IResult AuthenticationFailed() => Of(IntegrationErrorCodes.Gateway.Authentication.Failed.ToError());

    /// <summary>403: a signed query the partner may not ask.</summary>
    public static IResult QueryNotAllowed() => Of(IntegrationErrorCodes.Gateway.Query.NotAllowed.ToError());

    /// <summary>429 with <c>Retry-After</c> (whole seconds, rounded up).</summary>
    public static IResult TooManyRequests(HttpResponse response, TimeSpan retryAfter)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.RetryAfter = ((long)Math.Ceiling(Math.Max(0, retryAfter.TotalSeconds))).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Of(IntegrationErrorCodes.Gateway.RateLimit.Exceeded.ToError());
    }

    /// <summary>413: the body is over <paramref name="max"/> bytes.</summary>
    public static IResult BodyTooLarge(int max) => Of(IntegrationErrorCodes.Gateway.Body.TooLarge.ToError(("max", max)));

    /// <summary>414: the path and query are over <paramref name="max"/> characters.</summary>
    public static IResult QueryTooLong(int max) => Of(IntegrationErrorCodes.Gateway.Query.TooLong.ToError(("max", max)));

    /// <summary>400 with the partner-facing English <paramref name="detail"/> (what to send instead; never our internals).</summary>
    public static IResult Invalid(string detail) => Of(IntegrationErrorCodes.Gateway.Request.Invalid.ToError() with { Message = detail });

    /// <summary>
    /// 422: the connector refused the query on its merits; its code for the partner travels as <c>vendorCode</c> in
    /// <c>details[].params</c> (plan §6, §8), its partner-facing message as the detail when it gave one, and the
    /// <c>errorId</c> of our log line so the partner can quote it (as before E4).
    /// </summary>
    public static IResult QueryRefused(string? rejectionCode, string? message, string? errorId)
    {
        var error = IntegrationErrorCodes.Gateway.Query.Refused.ToError();
        if (!string.IsNullOrWhiteSpace(message))
        {
            error = error with { Message = message };
        }

        if (!string.IsNullOrWhiteSpace(rejectionCode))
        {
            error = error with { Params = new Dictionary<string, object>(StringComparer.Ordinal) { ["vendorCode"] = rejectionCode } };
        }

        var problem = ErrorProblems.Create(error);
        if (!string.IsNullOrWhiteSpace(errorId))
        {
            problem.Extensions[ErrorProblems.ErrorIdMember] = errorId;
        }

        return Results.Problem(problem);
    }

    /// <summary>503 with the <c>errorId</c> to quote to us: the answer is not available now (no reason given).</summary>
    public static IResult AnswerUnavailable(string? errorId) =>
        Of(IntegrationErrorCodes.Gateway.Answer.Unavailable.ToError() with { ErrorId = errorId });

    private static IResult Of(Error error) => Results.Problem(ErrorProblems.Create(error));
}
