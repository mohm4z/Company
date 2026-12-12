using System.Net.Http.Headers;

namespace Workflow.Conformance;

/// <summary>
/// Where the kit points (docs/plans/WORKFLOW-PLAN.md §9): the base address of a running Workflow service, reached directly
/// or through the gateway, and the access token its calls carry. Both come from the environment, so the same kit runs
/// against any deployment over plain HTTP and knows nothing of the engine's code.
/// </summary>
public sealed class ConformanceTarget
{
    /// <summary>The base address, for example <c>http://localhost:5067</c> or <c>https://host/api/workflow</c>.</summary>
    public const string UrlVariable = "WORKFLOW_CONFORMANCE_URL";

    /// <summary>The access token of the user the kit acts as. Optional for the suites that need no sign-in.</summary>
    public const string TokenVariable = "WORKFLOW_CONFORMANCE_TOKEN";

    private ConformanceTarget(Uri baseAddress, string? token)
    {
        BaseAddress = baseAddress;
        Token = token;
    }

    public Uri BaseAddress { get; }

    public string? Token { get; }

    /// <summary>The target named by the environment; null when the kit is not pointed at a deployment.</summary>
    public static ConformanceTarget? FromEnvironment() =>
        From(Environment.GetEnvironmentVariable(UrlVariable), Environment.GetEnvironmentVariable(TokenVariable));

    public static ConformanceTarget? From(string? url, string? token)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"{UrlVariable} must be an absolute http or https address.");
        }

        // A relative path replaces the last segment of a base address that does not end with a slash:
        // https://host/api/workflow + health would become https://host/api/health.
        var withSlash = address.AbsoluteUri.EndsWith('/') ? address : new Uri(address.AbsoluteUri + "/");
        return new ConformanceTarget(withSlash, string.IsNullOrWhiteSpace(token) ? null : token.Trim());
    }

    /// <summary>A client for the suites: every request goes to the target and carries the token when there is one.</summary>
    public HttpClient CreateClient()
    {
        var client = new HttpClient { BaseAddress = BaseAddress };
        if (Token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }

        return client;
    }
}
