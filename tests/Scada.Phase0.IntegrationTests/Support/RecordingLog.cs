using System.Collections.Concurrent;
using Scada.Core;

namespace Scada.Phase0.IntegrationTests.Support;

internal sealed record LogEntry(string Level, string EventName, IReadOnlyDictionary<string, object?> Fields, Exception? Exception);

/// <summary>Thread-safe in-memory <see cref="IPhase0Log"/> used by in-process integration tests.</summary>
internal sealed class RecordingLog : IPhase0Log
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    public void Info(string eventName, IReadOnlyDictionary<string, object?> fields)
        => _entries.Enqueue(new LogEntry("Info", eventName, Copy(fields), null));

    public void Warn(string eventName, IReadOnlyDictionary<string, object?> fields)
        => _entries.Enqueue(new LogEntry("Warn", eventName, Copy(fields), null));

    public void Error(string eventName, Exception? ex, IReadOnlyDictionary<string, object?> fields)
        => _entries.Enqueue(new LogEntry("Error", eventName, Copy(fields), ex));

    public bool HasEvent(string eventName)
        => _entries.Any(e => string.Equals(e.EventName, eventName, StringComparison.Ordinal));

    public bool HasEventContaining(string fragment)
        => _entries.Any(e => e.EventName.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    public bool HasLevel(string level)
        => _entries.Any(e => string.Equals(e.Level, level, StringComparison.OrdinalIgnoreCase));

    public string EventSummary()
        => string.Join(", ", _entries.Select(e => e.EventName));

    private static IReadOnlyDictionary<string, object?> Copy(IReadOnlyDictionary<string, object?>? fields)
        => fields is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(fields);
}
