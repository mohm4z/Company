using System.Text.RegularExpressions;
using BB.Jobs.Hosting;

namespace BB.Jobs.Definitions;

/// <summary>
/// Every job definition of the worker, with the environment's overrides applied (<c>Jobs:Definitions:&lt;id&gt;:Cron</c>
/// / <c>:TimeZone</c>, default time zone <c>Jobs:TimeZone</c>). Built and checked once when the worker registers its
/// jobs: a definition that breaks a rule stops the worker at start, not at its first run.
/// </summary>
public sealed partial class JobDefinitionRegistry
{
    private readonly Dictionary<string, JobRegistration> _registrations;

    internal JobDefinitionRegistry(string serviceName, IEnumerable<JobRegistration> registrations, JobsOptions options)
    {
        ServiceName = serviceName;
        var errors = new List<string>();
        _registrations = new Dictionary<string, JobRegistration>(StringComparer.Ordinal);

        foreach (var registration in registrations)
        {
            var definition = registration.Definition;
            if (_registrations.ContainsKey(definition.Id))
            {
                errors.Add($"Job definition '{definition.Id}' is registered twice.");
                continue;
            }

            options.Definitions.TryGetValue(definition.Id, out var change);
            var effective = definition with
            {
                Cron = string.IsNullOrWhiteSpace(change?.Cron) ? definition.Cron : change.Cron.Trim(),
                TimeZone = !string.IsNullOrWhiteSpace(change?.TimeZone) ? change.TimeZone.Trim()
                    : definition.TimeZone ?? options.TimeZone,
            };
            errors.AddRange(Check(serviceName, effective));
            _registrations[definition.Id] = registration.WithDefinition(effective);
        }

        errors.AddRange(options.Definitions.Keys
            .Where(id => !_registrations.ContainsKey(id))
            .Select(id => $"'{JobsOptions.SectionName}:Definitions:{id}' configures a job definition this worker does not have."));

        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Invalid job definitions: " + string.Join(" ", errors));
        }
    }

    /// <summary>The service the worker runs jobs for (<c>sales</c>); every definition id starts with it.</summary>
    public string ServiceName { get; }

    /// <summary>Every definition, as configured for this environment.</summary>
    public IReadOnlyCollection<JobDefinition> Definitions => [.. _registrations.Values.Select(r => r.Definition)];

    /// <summary>The <see cref="JobKind.Recurring"/> definitions.</summary>
    public IReadOnlyCollection<JobDefinition> Recurring => [.. Definitions.Where(d => d.Kind == JobKind.Recurring)];

    public bool TryGet(string definitionId, out JobDefinition definition)
    {
        if (_registrations.TryGetValue(definitionId, out var registration))
        {
            definition = registration.Definition;
            return true;
        }

        definition = null!;
        return false;
    }

    internal bool TryGetRegistration(string definitionId, out JobRegistration registration) =>
        _registrations.TryGetValue(definitionId, out registration!);

    /// <summary>The time zone of a recurring definition's cron (checked when the registry was built).</summary>
    public static TimeZoneInfo TimeZoneOf(JobDefinition definition) =>
        TimeZoneInfo.FindSystemTimeZoneById(definition.TimeZone ?? "UTC");

    internal static IEnumerable<string> Check(string serviceName, JobDefinition definition)
    {
        var id = definition.Id ?? string.Empty;
        if (!DefinitionId().IsMatch(id) || id.Length > JobDefinition.MaxIdLength)
        {
            yield return $"'{id}' is not a definition id: <service>.<area>.<action>, lower case letters, digits and dashes, at most {JobDefinition.MaxIdLength} characters.";
        }
        else if (!id.StartsWith(serviceName + ".", StringComparison.Ordinal))
        {
            yield return $"'{id}' must start with the service name '{serviceName}.'.";
        }

        if (string.IsNullOrWhiteSpace(definition.Name) || string.IsNullOrWhiteSpace(definition.NameAr))
        {
            yield return $"'{id}' needs an English and an Arabic name.";
        }

        if (definition.Retries is < 0 or > 10)
        {
            yield return $"'{id}': Retries must be between 0 and 10.";
        }

        if (definition.RetryDelaysSeconds is { } delays && (delays.Count == 0 || delays.Any(d => d < 0)))
        {
            yield return $"'{id}': RetryDelaysSeconds must hold at least one value and no negative one.";
        }

        if (definition.Timeout <= TimeSpan.Zero)
        {
            yield return $"'{id}': Timeout must be positive.";
        }

        if (definition.Queue is not (JobDefinition.DefaultQueue or JobDefinition.CriticalQueue))
        {
            yield return $"'{id}': Queue must be '{JobDefinition.DefaultQueue}' or '{JobDefinition.CriticalQueue}'.";
        }

        if (definition.Kind == JobKind.Recurring)
        {
            if (string.IsNullOrWhiteSpace(definition.Cron) || definition.Cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is not (5 or 6))
            {
                yield return $"'{id}' is recurring: Cron must have 5 fields (or 6 with seconds), got '{definition.Cron}'.";
            }
        }
        else if (!string.IsNullOrWhiteSpace(definition.Cron))
        {
            yield return $"'{id}' is on demand: only recurring definitions have a Cron.";
        }

        string? timeZoneError = null;
        try
        {
            _ = TimeZoneOf(definition);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            timeZoneError = $"'{id}': time zone '{definition.TimeZone}' is unknown.";
        }

        if (timeZoneError is not null)
        {
            yield return timeZoneError;
        }
    }

    internal static bool IsServiceName(string serviceName) => ServiceNamePattern().IsMatch(serviceName);

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*){2,}$")]
    private static partial Regex DefinitionId();

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex ServiceNamePattern();
}
