using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Spaarke.Scheduling.Tests;

/// <summary>Captures formatted log entries so a test can assert what the host said, and how often.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

    /// <summary>Each entry's structured state (the named template values, e.g. <c>RunId</c>), in log order.</summary>
    public ConcurrentQueue<(string Message, IReadOnlyDictionary<string, object?> Values)> Structured { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Record(logLevel, state, formatter(state, exception));

    private void Record<TState>(LogLevel level, TState state, string message)
    {
        Entries.Enqueue((level, message));
        var values = new Dictionary<string, object?>();
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (var (key, value) in pairs) values[key] = value;
        }
        Structured.Enqueue((message, values));
    }

    /// <summary>The structured <c>RunId</c> of every entry whose message contains <paramref name="fragment"/>.</summary>
    public List<Guid> RunIdsOf(string fragment) =>
        Structured
            .Where(e => e.Message.Contains(fragment, StringComparison.Ordinal) && e.Values.TryGetValue("RunId", out var v) && v is Guid)
            .Select(e => (Guid)e.Values["RunId"]!)
            .ToList();

    public int Count(LogLevel level, string fragment) =>
        Entries.Count(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));
}
