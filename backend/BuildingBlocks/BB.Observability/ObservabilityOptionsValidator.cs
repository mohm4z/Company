using Microsoft.Extensions.Options;

namespace BB.Observability;

/// <summary>Invalid logging configuration stops the service at startup (docs/plans/LOGGING-PLAN.md §5).</summary>
internal sealed class ObservabilityOptionsValidator : IValidateOptions<ObservabilityOptions>
{
    public ValidateOptionsResult Validate(string? name, ObservabilityOptions options)
    {
        var failures = new List<string>();

        if (!Enum.IsDefined(options.Console.Format))
        {
            failures.Add($"Observability:Console:Format must be {string.Join(" or ", Enum.GetNames<ConsoleLogFormat>())}.");
        }

        var es = options.Elasticsearch;
        if (es.Enabled)
        {
            if (es.Endpoints.Count == 0)
            {
                failures.Add("Observability:Elasticsearch:Endpoints needs at least one URL when the sink is enabled.");
            }

            foreach (var endpoint in es.Endpoints)
            {
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    failures.Add($"Observability:Elasticsearch:Endpoints contains '{endpoint}', which is not an http(s) URL.");
                }
            }

            var hasApiKey = !string.IsNullOrWhiteSpace(es.ApiKey);
            var hasUser = !string.IsNullOrWhiteSpace(es.Username);
            if (hasApiKey == hasUser)
            {
                failures.Add("Observability:Elasticsearch needs either Username and Password or ApiKey (exactly one of them).");
            }
            else if (hasUser && string.IsNullOrEmpty(es.Password))
            {
                failures.Add("Observability:Elasticsearch:Password is empty.");
            }

            if (es.BufferSize < 100)
            {
                failures.Add("Observability:Elasticsearch:BufferSize must be at least 100.");
            }
        }

        foreach (var path in options.RequestLogging.ExcludePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/'))
            {
                failures.Add($"Observability:RequestLogging:ExcludePaths entry '{path}' must start with '/'.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
