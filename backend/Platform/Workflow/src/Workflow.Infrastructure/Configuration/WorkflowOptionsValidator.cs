using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Workflow.Application.Configuration;

namespace Workflow.Infrastructure.Configuration;

/// <summary>
/// Wrong <c>Workflow</c> settings stop the service at start, each named with its key (<c>ValidateOnStart</c>). The
/// values are checked by <see cref="WorkflowOptions.Validate"/>. What is added here can only be seen in the settings as
/// they were written: the configuration binder leaves out, without a word, an entry of a dictionary that it cannot
/// read. A week written in the wrong form would then count as every day, all day, and a client as not registered.
/// </summary>
internal sealed class WorkflowOptionsValidator(IConfiguration settings) : IValidateOptions<WorkflowOptions>
{
    private const string ClientFlags =
        $"{nameof(WorkflowClientOptions.MayActForPeople)} and {nameof(WorkflowClientOptions.MayWriteDirectory)}, each true or false";

    private const string WeekKey =
        $"{nameof(WorkflowOptions.Calendars)}:{nameof(WorkflowCalendarsOptions.Default)}:{nameof(WorkflowCalendarOptions.Week)}";

    public ValidateOptionsResult Validate(string? name, WorkflowOptions options)
    {
        var failures = options.Validate().Concat(ClientsNotRead(options)).Concat(DaysNotRead()).ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private IEnumerable<string> ClientsNotRead(WorkflowOptions options)
    {
        foreach (var client in settings.GetSection(nameof(WorkflowOptions.Clients)).GetChildren())
        {
            if (client.GetChildren().FirstOrDefault(setting => !IsClientFlag(setting)) is { } unread)
            {
                yield return $"{unread.Path} cannot be read: a client has {ClientFlags}.";
            }
            else if (!options.Clients.ContainsKey(client.Key))
            {
                yield return $"{client.Path} cannot be read: write the code of the client with {ClientFlags}.";
            }
        }
    }

    private IEnumerable<string> DaysNotRead()
    {
        foreach (var day in settings.GetSection(WeekKey).GetChildren())
        {
            var intervals = day.GetChildren().ToList();
            if (intervals.Count == 0 && !string.IsNullOrEmpty(day.Value))
            {
                yield return $"{day.Path} cannot be read: write the intervals of a day as a list, not as the text '{day.Value}'.";
            }
            else if (intervals.FirstOrDefault(interval => interval.GetChildren().Any()) is { } unread)
            {
                yield return $"{unread.Path} cannot be read: an interval is a text such as 08:00-16:00.";
            }
        }
    }

    private static bool IsClientFlag(IConfigurationSection setting) =>
        (string.Equals(setting.Key, nameof(WorkflowClientOptions.MayActForPeople), StringComparison.OrdinalIgnoreCase)
            || string.Equals(setting.Key, nameof(WorkflowClientOptions.MayWriteDirectory), StringComparison.OrdinalIgnoreCase))
        && bool.TryParse(setting.Value, out _);
}
