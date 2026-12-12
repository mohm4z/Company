namespace BB.Observability.BrowserErrors;

/// <summary>
/// A JavaScript error of a signed-in user, forwarded by Web.Bff (docs/plans/LOGGING-PLAN.md §10 "Browser errors"). Every value
/// comes from the browser and has been checked and cut to size by the caller; the user is not part of it: the log
/// takes <c>user.id</c> from the request's token.
/// </summary>
public sealed record BrowserErrorReport
{
    /// <summary>The reference shown to the user, made in the browser (<c>XXXX-XXXX</c>).</summary>
    public required string ErrorId { get; init; }

    /// <summary><c>render</c>, <c>uncaught</c>, <c>promise</c> or <c>chunk-load</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>The error's name (<c>TypeError</c>).</summary>
    public string? Type { get; init; }

    public string? Message { get; init; }

    public string? StackTrace { get; init; }

    /// <summary><c>location.pathname</c>: never a query string or hash.</summary>
    public string? UrlPath { get; init; }

    /// <summary>The React Router pattern of the page (<c>/sales/customers/:id</c>).</summary>
    public string? Route { get; init; }

    /// <summary>The frontend build (<c>0.0.0+7438c48</c>): the document's <c>service.version</c>.</summary>
    public string? AppVersion { get; init; }

    /// <summary>The trace id of the last API call before the error, to jump to its request story.</summary>
    public string? LastTraceId { get; init; }

    public string? UserAgent { get; init; }

    /// <summary>When it happened, by the browser's clock (<c>event.created</c>).</summary>
    public DateTimeOffset? OccurredAt { get; init; }
}

/// <summary>Writes browser errors as <c>web-frontend</c> documents (registered by <c>AddBrowserErrorLog()</c>).</summary>
public interface IBrowserErrorLog
{
    void Write(BrowserErrorReport report);
}
