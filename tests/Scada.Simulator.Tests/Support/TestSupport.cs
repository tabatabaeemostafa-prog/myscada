using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Scada.Core;

namespace Scada.Simulator.Tests.Support;

/// <summary>Disposable unique temporary directory used as the working/config/state root for a test.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"scada-sim-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string[] Entries() => Directory.GetFileSystemEntries(Path);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch (Exception)
        {
            // Best-effort cleanup of a temp test directory.
        }
    }
}

internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string because)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
                return;

            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Timed out after {timeout.TotalMilliseconds:F0}ms waiting until: {because}");

            await Task.Delay(15).ConfigureAwait(false);
        }
    }

    public static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

internal sealed record LogEntry(string Level, string EventName, IReadOnlyDictionary<string, object?> Fields, Exception? Exception);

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

    public string EventSummary() => string.Join(", ", _entries.Select(e => e.EventName));

    private static IReadOnlyDictionary<string, object?> Copy(IReadOnlyDictionary<string, object?>? fields)
        => fields is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(fields);
}

/// <summary>Subscribes to an <see cref="ISignalClient"/> and waits for samples/state transitions with bounded timeouts.</summary>
internal sealed class ClientProbe
{
    private readonly object _gate = new();
    private readonly List<SignalSample> _samples = new();
    private readonly List<CommunicationState> _states = new();

    public ClientProbe(ISignalClient client)
    {
        client.SampleReceived += (_, sample) =>
        {
            lock (_gate)
                _samples.Add(sample);
        };
        client.StateChanged += (_, state) =>
        {
            lock (_gate)
                _states.Add(state);
        };
    }

    public SignalSample[] Samples
    {
        get
        {
            lock (_gate)
                return _samples.ToArray();
        }
    }

    public CommunicationState[] States
    {
        get
        {
            lock (_gate)
                return _states.ToArray();
        }
    }

    public async Task<SignalSample> WaitForSampleAsync(Func<SignalSample, bool> predicate, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            SignalSample? match = Samples.FirstOrDefault(predicate);
            if (match is not null)
                return match;

            if (sw.Elapsed >= timeout)
                throw new TimeoutException(
                    $"No matching sample within {timeout.TotalMilliseconds:F0}ms. Observed {Samples.Length} sample(s): " +
                    string.Join("; ", Samples.Select(s => $"{s.SignalId}/{s.Value.ToDisplayString()}/{s.Quality}/{s.ChangeReason}@{s.SourceTimestamp:O}")));

            await Task.Delay(15).ConfigureAwait(false);
        }
    }
}
