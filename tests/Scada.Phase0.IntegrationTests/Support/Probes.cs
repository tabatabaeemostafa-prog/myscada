using System.Collections.Concurrent;
using Scada.Core;
using Scada.Protocol.Iec104;

namespace Scada.Phase0.IntegrationTests.Support;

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
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var match = Samples.FirstOrDefault(predicate);
            if (match is not null)
                return match;

            if (sw.Elapsed >= timeout)
                throw new TimeoutException(
                    $"No matching sample within {timeout.TotalMilliseconds:F0}ms. Observed {Samples.Length} sample(s): " +
                    string.Join("; ", Samples.Select(s => $"{s.Value.ToDisplayString()}/{s.Quality}/{s.ChangeReason}@{s.SourceTimestamp:O}")));

            await Task.Delay(15).ConfigureAwait(false);
        }
    }

    public async Task<SignalSample[]> WaitForSampleCountAsync(int count, TimeSpan timeout)
    {
        await Wait.UntilAsync(() => Samples.Length >= count, timeout, $"at least {count} sample(s) received (observed {Samples.Length})");
        return Samples;
    }
}

/// <summary>Subscribes to an <see cref="AcquisitionRunner"/> and waits for samples/state changes with bounded timeouts.</summary>
internal sealed class RunnerProbe
{
    private readonly object _gate = new();
    private readonly List<SignalSample> _samples = new();
    private readonly List<RunnerStateChange> _states = new();

    public RunnerProbe(AcquisitionRunner runner)
    {
        runner.SampleReceived += (_, sample) =>
        {
            lock (_gate)
                _samples.Add(sample);
        };
        runner.StateChanged += (_, change) =>
        {
            lock (_gate)
                _states.Add(change);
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

    public RunnerStateChange[] States
    {
        get
        {
            lock (_gate)
                return _states.ToArray();
        }
    }

    public async Task<SignalSample> WaitForSampleAsync(Func<SignalSample, bool> predicate, TimeSpan timeout)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var match = Samples.FirstOrDefault(predicate);
            if (match is not null)
                return match;

            if (sw.Elapsed >= timeout)
                throw new TimeoutException(
                    $"No matching sample within {timeout.TotalMilliseconds:F0}ms. Observed {Samples.Length} sample(s): " +
                    string.Join("; ", Samples.Select(s => $"{s.Value.ToDisplayString()}/{s.Quality}/{s.ChangeReason}@{s.SourceTimestamp:O}")) +
                    $". States: {string.Join(", ", States.Select(s => $"{s.State}({s.Attempt},{s.Reason})"))}");

            await Task.Delay(15).ConfigureAwait(false);
        }
    }

    public async Task<RunnerStateChange> WaitForStateAsync(Func<RunnerStateChange, bool> predicate, TimeSpan timeout)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var match = States.FirstOrDefault(predicate);
            if (match is not null)
                return match;

            if (sw.Elapsed >= timeout)
                throw new TimeoutException(
                    $"No matching runner state within {timeout.TotalMilliseconds:F0}ms. States: {string.Join(", ", States.Select(s => $"{s.State}({s.Attempt},{s.Reason})"))}");

            await Task.Delay(15).ConfigureAwait(false);
        }
    }
}
