using System.Collections.Frozen;
using System.Text.Json;
using Workflow.Contracts.Events;

namespace Platform.Workflow.Client;

/// <summary>
/// Reads the events of the Workflow service as their records. A reader gets the name of the event from the
/// <c>event-type</c> header of the message and its text from the value.
/// </summary>
public static class WorkflowEventReader
{
    /// <summary>The wire options of the platform.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);

    private static readonly FrozenDictionary<string, Type> Types = typeof(CaseStarted).Assembly.GetExportedTypes()
        .Where(type => type is { IsClass: true, IsAbstract: false, Namespace: "Workflow.Contracts.Events" })
        .ToFrozenDictionary(type => type.Name, StringComparer.Ordinal);

    /// <summary>The names of the events this version of the package knows.</summary>
    public static IReadOnlyCollection<string> Known => Types.Keys;

    /// <summary>
    /// The event as its record; null for a name this version does not know (a newer service may send more: a
    /// reader skips what it does not know).
    /// </summary>
    public static object? Read(string eventType, string payload)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        ArgumentNullException.ThrowIfNull(payload);
        return Types.TryGetValue(eventType, out var type) ? JsonSerializer.Deserialize(payload, type, Options) : null;
    }

    /// <summary>The event when it is a <typeparamref name="TEvent"/>; false for any other event.</summary>
    public static bool TryRead<TEvent>(string eventType, string payload, out TEvent @event)
        where TEvent : class
    {
        @event = null!;
        if (!string.Equals(eventType, typeof(TEvent).Name, StringComparison.Ordinal))
        {
            return false;
        }

        @event = JsonSerializer.Deserialize<TEvent>(payload, Options)!;
        return @event is not null;
    }
}
