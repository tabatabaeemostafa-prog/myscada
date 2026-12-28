using System.Diagnostics;
using Scada.Core;

namespace Scada.Protocol.Iec104.Tests.Support;

internal enum ConnectOutcome
{
    Succeed,
    Fail,
    BlockUntilCancelled,
}

internal enum GiOutcome
{
    Succeed,
    Fail,
    BlockUntilCancelled,
}

internal sealed class FakeClientScript
{
    public ConnectOutcome Connect { get; init; } = ConnectOutcome.Succeed;
    public Exception? ConnectException { get; init; }
    public GiOutcome Gi { get; init; } = GiOutcome.Succeed;
    public Exception? GiException { get; init; }
    public bool DisconnectImmediatelyWhenWaiting { get; init; }
}

internal sealed record ConnectRecord(int Instance, double StartMs, double? EndMs, bool Succeeded, bool Cancelled);

internal sealed record GiRecord(int Instance, double StartMs, double? EndMs, bool Succeeded, bool Cancelled);

/// <summary>Creates scripted <see cref="FakeSignalClient"/> instances (one per attempt) and records every call.</summary>
internal sealed class FakeClientFactory
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private readonly Func<int, FakeClientScript> _scriptForInstance;
    private readonly object _gate = new();
    private readonly List<FakeSignalClient> _instances = new();
    private readonly List<ConnectRecord> _connects = new();
    private readonly List<GiRecord> _gis = new();
    private int _disconnectCalls;
    private int _disposeCalls;

    public FakeClientFactory(Func<int, FakeClientScript> scriptForInstance)
        => _scriptForInstance = scriptForInstance;

    public FakeClientFactory(FakeClientScript script)
        : this(_ => script)
    {
    }

    public static double NowMs => Clock.Elapsed.TotalMilliseconds;

    public FakeSignalClient Create()
    {
        lock (_gate)
        {
            int number = _instances.Count + 1;
            var client = new FakeSignalClient(this, number, _scriptForInstance(number));
            _instances.Add(client);
            return client;
        }
    }

    internal void RecordConnectStart(int instance)
    {
        lock (_gate)
            _connects.Add(new ConnectRecord(instance, NowMs, null, false, false));
    }

    internal void RecordConnectEnd(int instance, bool succeeded, bool cancelled)
    {
        lock (_gate)
        {
            int index = _connects.FindLastIndex(r => r.Instance == instance && r.EndMs is null);
            if (index >= 0)
                _connects[index] = _connects[index] with { EndMs = NowMs, Succeeded = succeeded, Cancelled = cancelled };
        }
    }

    internal void RecordGiStart(int instance)
    {
        lock (_gate)
            _gis.Add(new GiRecord(instance, NowMs, null, false, false));
    }

    internal void RecordGiEnd(int instance, bool succeeded, bool cancelled)
    {
        lock (_gate)
        {
            int index = _gis.FindLastIndex(r => r.Instance == instance && r.EndMs is null);
            if (index >= 0)
                _gis[index] = _gis[index] with { EndMs = NowMs, Succeeded = succeeded, Cancelled = cancelled };
        }
    }

    internal void RecordDisconnect() => Interlocked.Increment(ref _disconnectCalls);

    internal void RecordDispose() => Interlocked.Increment(ref _disposeCalls);

    public FakeSignalClient[] Instances
    {
        get
        {
            lock (_gate)
                return _instances.ToArray();
        }
    }

    public ConnectRecord[] Connects
    {
        get
        {
            lock (_gate)
                return _connects.ToArray();
        }
    }

    public GiRecord[] Gis
    {
        get
        {
            lock (_gate)
                return _gis.ToArray();
        }
    }

    public int DisconnectCalls => Volatile.Read(ref _disconnectCalls);

    public int DisposeCalls => Volatile.Read(ref _disposeCalls);
}

/// <summary>Scriptable in-memory <see cref="ISignalClient"/> for AcquisitionRunner tests. Never touches the network.</summary>
internal sealed class FakeSignalClient : ISignalClient
{
    private readonly FakeClientFactory _factory;
    private readonly FakeClientScript _script;
    private readonly TaskCompletionSource _connectStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _giStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _waitStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CommunicationState _state = CommunicationState.Disconnected;

    internal FakeSignalClient(FakeClientFactory factory, int instanceNumber, FakeClientScript script)
    {
        _factory = factory;
        InstanceNumber = instanceNumber;
        _script = script;
    }

    public int InstanceNumber { get; }

    public CommunicationState State => _state;

    public event EventHandler<SignalSample>? SampleReceived;

    public event EventHandler<CommunicationState>? StateChanged;

    public Task ConnectStarted => _connectStarted.Task;

    public Task GiStarted => _giStarted.Task;

    public Task WaitForDisconnectStarted => _waitStarted.Task;

    public bool IsWaitingForDisconnect { get; private set; }

    public async Task ConnectAsync(CancellationToken ct)
    {
        _connectStarted.TrySetResult();
        _factory.RecordConnectStart(InstanceNumber);
        SetState(CommunicationState.Connecting);
        ct.ThrowIfCancellationRequested();

        switch (_script.Connect)
        {
            case ConnectOutcome.BlockUntilCancelled:
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _factory.RecordConnectEnd(InstanceNumber, succeeded: false, cancelled: true);
                    SetState(CommunicationState.Disconnected);
                    throw;
                }

                break;

            case ConnectOutcome.Fail:
                _factory.RecordConnectEnd(InstanceNumber, succeeded: false, cancelled: false);
                SetState(CommunicationState.Disconnected);
                throw _script.ConnectException ?? new TimeoutException($"Fake connect failure (instance {InstanceNumber})");
        }

        _factory.RecordConnectEnd(InstanceNumber, succeeded: true, cancelled: false);
        SetState(CommunicationState.Connected);
    }

    public async Task RequestInitialValuesAsync(CancellationToken ct)
    {
        _giStarted.TrySetResult();
        _factory.RecordGiStart(InstanceNumber);
        try
        {
            if (_script.Gi == GiOutcome.BlockUntilCancelled)
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
            else if (_script.Gi == GiOutcome.Fail)
            {
                throw _script.GiException ?? new TimeoutException($"Fake GI failure (instance {InstanceNumber})");
            }

            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            _factory.RecordGiEnd(InstanceNumber, succeeded: false, cancelled: true);
            throw;
        }
        catch
        {
            _factory.RecordGiEnd(InstanceNumber, succeeded: false, cancelled: false);
            throw;
        }

        _factory.RecordGiEnd(InstanceNumber, succeeded: true, cancelled: false);
    }

    public async Task WaitForDisconnectAsync(CancellationToken ct)
    {
        IsWaitingForDisconnect = true;
        _waitStarted.TrySetResult();

        if (_script.DisconnectImmediatelyWhenWaiting)
        {
            _disconnected.TrySetResult();
            return;
        }

        await _disconnected.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Test hook: simulates the remote side closing the connection while the runner waits.</summary>
    public void SimulateDisconnect()
    {
        SetState(CommunicationState.Disconnected);
        _disconnected.TrySetResult();
    }

    /// <summary>Test hook: raises a received sample.</summary>
    public void RaiseSample(SignalSample sample) => SampleReceived?.Invoke(this, sample);

    public Task DisconnectAsync(CancellationToken ct)
    {
        _factory.RecordDisconnect();
        SetState(CommunicationState.Disconnected);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _factory.RecordDispose();
        return ValueTask.CompletedTask;
    }

    private void SetState(CommunicationState newState)
    {
        if (_state == newState)
            return;

        _state = newState;
        StateChanged?.Invoke(this, newState);
    }
}
