using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace BB.Jobs.Tests.Support;

/// <summary>One log line with its scope values and message properties.</summary>
public sealed record LogEntry(
    string Category,
    LogLevel Level,
    EventId EventId,
    string Message,
    Exception? Exception,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>Keeps every line logged through it, with the values of the scopes open at the time.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly AsyncLocal<ScopeNode?> _scope = new();

    public ConcurrentQueue<LogEntry> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this);

    public IEnumerable<LogEntry> At(LogLevel level) => Entries.Where(e => e.Level == level);

    public void Dispose()
    {
    }

    private sealed record ScopeNode(object State, ScopeNode? Parent);

    private sealed class CapturingLogger(string category, CapturingLoggerProvider provider) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
        {
            var previous = provider._scope.Value;
            provider._scope.Value = new ScopeNode(state, previous);
            return new Pop(() => provider._scope.Value = previous);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
            var scopes = new List<object>();
            for (var node = provider._scope.Value; node is not null; node = node.Parent)
            {
                scopes.Add(node.State);
            }

            // Outermost first, so inner scopes win.
            foreach (var scope in Enumerable.Reverse(scopes))
            {
                AddPairs(properties, scope);
            }

            AddPairs(properties, state);
            provider.Entries.Enqueue(new LogEntry(category, logLevel, eventId, formatter(state, exception), exception, properties));
        }

        private static void AddPairs(Dictionary<string, object?> properties, object? state)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> nullable)
            {
                foreach (var pair in nullable)
                {
                    properties[pair.Key] = pair.Value;
                }
            }
            else if (state is IEnumerable<KeyValuePair<string, object>> pairs)
            {
                foreach (var pair in pairs)
                {
                    properties[pair.Key] = pair.Value;
                }
            }
        }
    }

    private sealed class Pop(Action pop) : IDisposable
    {
        public void Dispose() => pop();
    }
}
