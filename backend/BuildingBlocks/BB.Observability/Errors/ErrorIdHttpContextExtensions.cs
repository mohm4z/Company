using Microsoft.AspNetCore.Http;

namespace BB.Observability.Errors;

/// <summary>
/// The error id and the error codes of the current request, kept in <see cref="HttpContext.Items"/>:
/// <list type="bullet">
/// <item>the id by whoever created it (the exception handler, Web.Bff's proxy error handler), so the problem details
/// (<c>errorId</c>) and the request line (<c>error.id</c>) carry the same value;</item>
/// <item>the codes by the problem details writer (<c>AddPlatformObservability</c>, every answer of the service), so the
/// request line carries <c>error.code</c> and <c>error_codes</c> (docs/plans/ERROR-HANDLING-PLAN.md E5).</item>
/// </list>
/// </summary>
public static class ErrorIdHttpContextExtensions
{
    private static readonly object Key = new();
    private static readonly object CodesKey = new();

    public static void SetErrorId(this HttpContext httpContext, ErrorId errorId) => httpContext.Items[Key] = errorId;

    public static ErrorId? GetErrorId(this HttpContext httpContext) =>
        httpContext.Items.TryGetValue(Key, out var value) && value is ErrorId errorId ? errorId : null;

    /// <summary>Keeps the codes of the answer, most severe first (the order of the problem's <c>codes</c>).</summary>
    public static void SetErrorCodes(this HttpContext httpContext, IReadOnlyList<string> codes) => httpContext.Items[CodesKey] = codes;

    /// <summary>The codes of the answer, or an empty list when it was no problem answer of this service.</summary>
    public static IReadOnlyList<string> GetErrorCodes(this HttpContext httpContext) =>
        httpContext.Items.TryGetValue(CodesKey, out var value) && value is IReadOnlyList<string> codes ? codes : [];
}
