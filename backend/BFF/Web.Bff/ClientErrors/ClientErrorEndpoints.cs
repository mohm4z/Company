using System.Buffers;
using System.Globalization;
using System.Text.Json;
using BB.Observability;
using BB.Observability.BrowserErrors;
using BB.Observability.Errors;
using Microsoft.AspNetCore.Http.HttpResults;
using Web.Bff.RateLimiting;

namespace Web.Bff.ClientErrors;

/// <summary>
/// <c>POST /bff/client-errors</c>: JavaScript errors of signed-in users, written as <c>web-frontend</c> documents
/// (docs/plans/LOGGING-PLAN.md §10 "Browser errors", B1–B6). Web.Bff's own endpoint (not proxied), for signed-in users only,
/// at most 30 reports a minute per user, 16 KB per report. Answers <c>202</c> with no body; <c>400</c> for an invalid
/// error id, kind or body, <c>413</c> when too large. The user is the token's, never a value of the body.
/// </summary>
public static class ClientErrorEndpoints
{
    public const string Path = "/bff/client-errors";

    /// <summary>B6: the body is refused above 16 KB.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    public const int MaxMessageLength = 1_000;
    public const int MaxStackLength = 8_000;
    private const int MaxTypeLength = 200;
    private const int MaxPathLength = 2_000;
    private const int MaxRouteLength = 500;
    private const int MaxVersionLength = 100;
    private const int MaxUserAgentLength = 512;

    /// <summary>What the browser catches (B3).</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "render", "uncaught", "promise", "chunk-load" };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The browser error log (<c>BB.Observability</c>). The rate-limit policy is in <see cref="AuthRateLimiting"/>.</summary>
    public static TBuilder AddClientErrorReporting<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.AddBrowserErrorLog();
        return builder;
    }

    public static IEndpointRouteBuilder MapClientErrorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, Report)
            .RequireAuthorization()
            .RequireRateLimiting(AuthRateLimiting.ClientErrorsPolicy)
            .DisableAntiforgery();
        return app;
    }

    private static async Task<IResult> Report(HttpContext http, IBrowserErrorLog log)
    {
        if (http.Request.ContentLength > MaxBodyBytes)
        {
            return TooLarge();
        }

        var body = await ReadBodyAsync(http.Request.Body, http.RequestAborted);
        if (body is null)
        {
            return TooLarge();
        }

        ClientErrorRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<ClientErrorRequest>(body, Json);
        }
        catch (JsonException)
        {
            return Invalid("The body is not a valid error report.");
        }

        if (request is null)
        {
            return Invalid("The body is not a valid error report.");
        }

        if (!ErrorId.IsValid(request.ErrorId))
        {
            return Invalid("errorId must be XXXX-XXXX in Crockford base32.");
        }

        if (request.Kind is null || !Kinds.Contains(request.Kind))
        {
            return Invalid("kind must be render, uncaught, promise or chunk-load.");
        }

        log.Write(new BrowserErrorReport
        {
            ErrorId = request.ErrorId!,
            Kind = request.Kind,
            Type = Cut(request.Type, MaxTypeLength),
            Message = Cut(request.Message, MaxMessageLength),
            StackTrace = Cut(request.Stack, MaxStackLength),
            UrlPath = PathOnly(request.Path),
            Route = Cut(request.Route, MaxRouteLength),
            AppVersion = Cut(request.AppVersion, MaxVersionLength),
            LastTraceId = IsTraceId(request.LastTraceId) ? request.LastTraceId : null,
            UserAgent = Cut(http.Request.Headers.UserAgent.ToString(), MaxUserAgentLength),
            OccurredAt = DateTimeOffset.TryParse(request.OccurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var occurredAt)
                ? occurredAt
                : null,
        });
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>The body, or null when it is longer than <see cref="MaxBodyBytes"/> (a chunked body has no length).</summary>
    private static async Task<byte[]?> ReadBodyAsync(Stream body, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(MaxBodyBytes + 1);
        try
        {
            var length = 0;
            int read;
            while ((read = await body.ReadAsync(buffer.AsMemory(length, MaxBodyBytes + 1 - length), cancellationToken)) > 0)
            {
                length += read;
                if (length > MaxBodyBytes)
                {
                    return null;
                }
            }

            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary><c>url.path</c> only: anything from a <c>?</c> or <c>#</c> on is dropped (§11: no query string, no hash).</summary>
    internal static string? PathOnly(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var end = path.IndexOfAny(['?', '#']);
        path = end >= 0 ? path[..end] : path;
        return path.StartsWith('/') ? Cut(path, MaxPathLength) : null;
    }

    private static bool IsTraceId(string? value) =>
        value is { Length: 32 } && value.All(char.IsAsciiHexDigitLower) && value.Any(c => c != '0');

    private static string? Cut(string? value, int maxLength) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= maxLength ? value : value[..maxLength];

    private static ProblemHttpResult Invalid(string detail) =>
        TypedResults.Problem(title: "Invalid error report", detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private static ProblemHttpResult TooLarge() =>
        TypedResults.Problem(
            title: "Error report too large",
            detail: $"An error report can be at most {MaxBodyBytes} bytes.",
            statusCode: StatusCodes.Status413PayloadTooLarge);

    /// <summary>The body the frontend sends (<c>frontend/src/shared/errors/clientErrors.ts</c>).</summary>
    private sealed record ClientErrorRequest(
        string? ErrorId,
        string? Kind,
        string? Type,
        string? Message,
        string? Stack,
        string? Path,
        string? Route,
        string? AppVersion,
        string? LastTraceId,
        string? OccurredAt);
}
