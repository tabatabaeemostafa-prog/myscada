using System.Threading.Channels;
using lib60870;
using lib60870.CS101;
using lib60870.CS104;
using Scada.Core;

namespace Scada.Protocol.Iec104;

/// <summary>
/// Read-only IEC 60870-5-104 master adapter wrapping <see cref="Connection"/>.
/// All library callbacks are contained: received ASDUs are decoded inline and handed to a bounded async channel;
/// every timeout and cancellation is bounded; no command/write API exists on the public surface.
/// </summary>
public sealed class Iec104ClientAdapter : ISignalClient
{
    private const int ReceiveTimeoutMs = 1000;
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ConnectAbortTimeout = TimeSpan.FromSeconds(1);

    private readonly Iec104ConnectionOptions _options;
    private readonly IPhase0Log _log;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<SignalSample> _channel;
    private readonly CancellationTokenSource _consumerCts = new();
    private readonly Task _consumerTask;
    private readonly object _gate = new();

    private Session? _session;
    private CommunicationState _state = CommunicationState.Disconnected;
    private bool _disposed;

    public Iec104ClientAdapter(Iec104ConnectionOptions options, IPhase0Log log, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options.Validate();

        _channel = Channel.CreateBounded<SignalSample>(new BoundedChannelOptions(_options.MaxQueuedSamples)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _consumerTask = Task.Run(ConsumeSamplesAsync);
    }

    public CommunicationState State
    {
        get
        {
            lock (_gate)
                return _state;
        }
    }

    public event EventHandler<SignalSample>? SampleReceived;

    public event EventHandler<CommunicationState>? StateChanged;

    public async Task ConnectAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        Session? session = null;
        bool sessionInstalled = false;
        bool stateTouched = false;
        try
        {
            SetState(CommunicationState.Connecting);
            stateTouched = true;

            var apciParameters = CreateApciParameters(_options.T3KeepAlive);
            var alParameters = new ApplicationLayerParameters();
            var connection = new Connection(_options.Host, _options.Port, apciParameters, alParameters)
            {
                Autostart = false,
                ConnectTimeout = ToMilliseconds(_options.ConnectTimeout),
                ReceiveTimeout = ReceiveTimeoutMs,
            };

            session = new Session(connection);
            lock (_gate)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(Iec104ClientAdapter));
                if (_session is not null)
                    throw new InvalidOperationException("The IEC 104 adapter already has an active or pending connection.");
                _session = session;
                sessionInstalled = true;
            }

            connection.SetConnectionHandler(OnConnectionEvent, session);
            connection.SetASDUReceivedHandler(OnAsduReceived, session);

            // 1. TCP connect (bounded by ConnectTimeout and the caller's token).
            Task connectTask = Task.Run(connection.Connect, CancellationToken.None);
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(_options.ConnectTimeout);
                try
                {
                    await connectTask.WaitAsync(connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await AbortPendingTcpConnectAsync(connection, connectTask).ConfigureAwait(false);
                    throw new TimeoutException(
                        $"TCP connection to {_options.Host}:{_options.Port} was not established within {_options.ConnectTimeout.TotalMilliseconds:F0}ms.");
                }
                catch (OperationCanceledException)
                {
                    await AbortPendingTcpConnectAsync(connection, connectTask).ConfigureAwait(false);
                    throw;
                }
                catch (Exception)
                {
                    // Connection refused / socket errors are not timeouts: preserve the original exception so the
                    // acquisition runner can report reason=connection_failed instead of reason=timeout.
                    await AbortPendingTcpConnectAsync(connection, connectTask).ConfigureAwait(false);
                    throw;
                }
            }

            // 2. Explicit STARTDT handshake (Autostart=false), bounded by StartDtTimeout.
            try
            {
                connection.SendStartDT();
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to send STARTDT to {_options.Host}:{_options.Port}: {ex.Message}", ex);
            }

            try
            {
                await session.StartDtTcs.Task.WaitAsync(_options.StartDtTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(
                    $"STARTDT confirmation from {_options.Host}:{_options.Port} was not received within {_options.StartDtTimeout.TotalMilliseconds:F0}ms.");
            }

            // 3. Publish Connected atomically with respect to the CLOSED handler, so a connection that closed
            // between STARTDT_CON and this point is never announced as Connected.
            bool notifyConnected = false;
            lock (_gate)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(Iec104ClientAdapter));
                if (!ReferenceEquals(_session, session) || session.IsClosed)
                    throw new IOException("The connection was closed before the session became ready.");
                if (_state != CommunicationState.Connected)
                {
                    _state = CommunicationState.Connected;
                    notifyConnected = true;
                }
            }

            if (notifyConnected)
                RaiseStateChanged(CommunicationState.Connected);
        }
        catch
        {
            if (sessionInstalled && session is not null)
            {
                session.FailGi(new IOException("Connection attempt failed."));
                await CloseBoundedAsync(session.Connection).ConfigureAwait(false);
                session.MarkClosed();
                lock (_gate)
                {
                    if (ReferenceEquals(_session, session))
                        _session = null;
                }
            }

            if (stateTouched && (sessionInstalled || session is null))
                SetState(CommunicationState.Disconnected);

            throw;
        }
    }

    public async Task RequestInitialValuesAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        Session? session;
        lock (_gate)
            session = _session;

        if (session is null || session.IsClosed || State != CommunicationState.Connected)
            throw new InvalidOperationException("The IEC 104 connection is not established.");

        if (!session.TryBeginGi(out TaskCompletionSource giCompletion))
            throw new InvalidOperationException("A general interrogation is already in progress on this connection.");

        try
        {
            session.Connection.SendInterrogationCommand(
                CauseOfTransmission.ACTIVATION,
                _options.Point.CommonAddress,
                qoi: 20);
        }
        catch (Exception ex)
        {
            session.FailGi(new IOException($"Failed to send general interrogation: {ex.Message}", ex));
        }

        try
        {
            await giCompletion.Task.WaitAsync(_options.GiTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            session.AbandonGi(giCompletion);
            throw new TimeoutException(
                $"General interrogation did not terminate within {_options.GiTimeout.TotalMilliseconds:F0}ms (ca={_options.Point.CommonAddress}).");
        }
        catch (OperationCanceledException)
        {
            session.AbandonGi(giCompletion);
            throw;
        }
    }

    public async Task WaitForDisconnectAsync(CancellationToken ct)
    {
        Session? session;
        lock (_gate)
            session = _session;

        if (session is null)
            return;

        await session.ClosedTcs.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }

        if (session is not null)
        {
            session.FailGi(new IOException("Connection closed by the client."));
            await CloseBoundedAsync(session.Connection).ConfigureAwait(false);
            session.MarkClosed();
        }

        SetState(CommunicationState.Disconnected);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        try
        {
            await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal must never throw.
        }

        _channel.Writer.TryComplete();
        try
        {
            await _consumerTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _consumerCts.Cancel();
            try
            {
                await _consumerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A subscriber is still blocking the consumer; the cancelled loop will observe it when it returns.
            }
        }
        catch (Exception)
        {
            // Consumer faults are already logged inside the consumer loop.
        }

        if (_consumerTask.IsCompleted)
            _consumerCts.Dispose();
    }

    private async Task ConsumeSamplesAsync()
    {
        try
        {
            await foreach (SignalSample sample in _channel.Reader.ReadAllAsync(_consumerCts.Token).ConfigureAwait(false))
            {
                try
                {
                    SampleReceived?.Invoke(this, sample);
                }
                catch (Exception ex)
                {
                    _log.Error("sample_subscriber_failed", ex, Fields(("type", sample.Value.Type.ToString())));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Error("sample_consumer_failed", ex, Fields(("detail", ex.Message)));
        }
    }

    private void OnConnectionEvent(object parameter, ConnectionEvent connectionEvent)
    {
        if (parameter is not Session session)
            return;

        switch (connectionEvent)
        {
            case ConnectionEvent.STARTDT_CON_RECEIVED:
                session.StartDtTcs.TrySetResult();
                break;

            case ConnectionEvent.CLOSED:
                session.StartDtTcs.TrySetException(new IOException("Connection closed before STARTDT was confirmed."));
                session.MarkClosed();
                session.FailGi(new IOException("Connection closed by the remote side."));
                OnSessionEnded(session);
                break;

            case ConnectionEvent.CONNECT_FAILED:
                session.StartDtTcs.TrySetException(new IOException("Connection to the remote side failed."));
                session.MarkClosed();
                session.FailGi(new IOException("Connection to the remote side failed."));
                break;

            case ConnectionEvent.STOPDT_CON_RECEIVED:
                _log.Info("stopdt_confirmed", Fields(("host", _options.Host), ("port", _options.Port)));
                break;
        }
    }

    private bool OnAsduReceived(object parameter, ASDU asdu)
    {
        if (parameter is not Session session)
            return true;

        try
        {
            if (asdu is null)
                return true;

            if (asdu.TypeId == TypeID.C_IC_NA_1)
            {
                HandleInterrogationResponse(session, asdu);
                return true;
            }

            DateTimeOffset receiveTimestamp = TruncateToMilliseconds(_timeProvider.GetUtcNow());
            bool isGiSample = asdu.Cot == CauseOfTransmission.INTERROGATED_BY_STATION;
            bool isFirstSample = isGiSample && !session.FirstGiSampleDelivered;

            if (Iec104AsduMapper.TryDecode(asdu, _options.Point, receiveTimestamp, isFirstSample, out SignalSample? sample) &&
                sample is not null)
            {
                if (_channel.Writer.TryWrite(sample))
                {
                    // Mark the "first GI sample" as delivered only after it was actually queued.
                    if (isGiSample)
                        session.FirstGiSampleDelivered = true;
                }
                else
                {
                    bool disposed;
                    lock (_gate)
                        disposed = _disposed;

                    _log.Warn("sample_dropped", Fields(
                        ("reason", disposed ? "disposed" : "queue_full"),
                        ("capacity", _options.MaxQueuedSamples),
                        ("type_id", (int)asdu.TypeId),
                        ("cot", asdu.Cot.ToString())));
                }
            }
            else
            {
                _log.Warn("asdu_rejected", Fields(
                    ("reason", "decode_failed"),
                    ("type_id", (int)asdu.TypeId),
                    ("cot", asdu.Cot.ToString()),
                    ("ca", asdu.Ca),
                    ("is_test", asdu.IsTest),
                    ("is_negative", asdu.IsNegative)));
            }
        }
        catch (Exception ex)
        {
            _log.Error("asdu_handler_failed", ex, Fields(("detail", ex.Message)));
        }

        return true;
    }

    private void HandleInterrogationResponse(Session session, ASDU asdu)
    {
        if (asdu.IsTest)
        {
            _log.Warn("gi_response_rejected", Fields(
                ("reason", "test"),
                ("ca", asdu.Ca),
                ("cot", asdu.Cot.ToString())));
            return;
        }

        if (asdu.Ca != _options.Point.CommonAddress)
        {
            _log.Warn("gi_response_rejected", Fields(
                ("reason", "wrong_ca"),
                ("ca", asdu.Ca),
                ("expected_ca", _options.Point.CommonAddress),
                ("cot", asdu.Cot.ToString())));
            return;
        }

        if (asdu.Cot == CauseOfTransmission.ACTIVATION_CON)
        {
            if (asdu.IsNegative)
            {
                _log.Warn("gi_negative_confirmation", Fields(
                    ("ca", asdu.Ca),
                    ("cot", asdu.Cot.ToString())));
                session.FailGi(new InvalidOperationException($"General interrogation was negatively confirmed (ca={asdu.Ca})."));
            }
            else
            {
                _log.Info("gi_confirmed", Fields(("ca", asdu.Ca)));
            }

            return;
        }

        if (asdu.Cot == CauseOfTransmission.ACTIVATION_TERMINATION)
        {
            if (asdu.IsNegative)
            {
                _log.Warn("gi_negative_termination", Fields(
                    ("ca", asdu.Ca),
                    ("cot", asdu.Cot.ToString())));
                session.FailGi(new InvalidOperationException($"General interrogation was negatively terminated (ca={asdu.Ca})."));
            }
            else
            {
                _log.Info("gi_terminated", Fields(("ca", asdu.Ca)));
                session.CompleteGi();
            }

            return;
        }

        _log.Warn("gi_response_ignored", Fields(("cot", asdu.Cot.ToString()), ("ca", asdu.Ca)));
    }

    private void OnSessionEnded(Session session)
    {
        bool notify = false;
        lock (_gate)
        {
            if (ReferenceEquals(_session, session) && _state == CommunicationState.Connected)
            {
                _state = CommunicationState.Disconnected;
                notify = true;
            }
        }

        if (notify)
            RaiseStateChanged(CommunicationState.Disconnected);
    }

    private void SetState(CommunicationState newState)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_state != newState)
            {
                _state = newState;
                changed = true;
            }
        }

        if (changed)
            RaiseStateChanged(newState);
    }

    private void RaiseStateChanged(CommunicationState newState)
    {
        try
        {
            StateChanged?.Invoke(this, newState);
        }
        catch (Exception ex)
        {
            _log.Warn("state_subscriber_failed", Fields(("state", newState.ToString()), ("detail", ex.Message)));
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(Iec104ClientAdapter));
        }
    }

    private static APCIParameters CreateApciParameters(TimeSpan t3KeepAlive)
    {
        int t3Seconds = Math.Clamp((int)Math.Ceiling(t3KeepAlive.TotalSeconds), 1, 255);
        int t1Seconds = Math.Clamp((int)Math.Ceiling(t3KeepAlive.TotalSeconds * 2d), 1, 255);
        int t2Seconds = Math.Clamp(t3Seconds - 1, 1, 10);
        return new APCIParameters
        {
            T0 = 10,
            T1 = t1Seconds,
            T2 = t2Seconds,
            T3 = t3Seconds,
        };
    }

    private static int ToMilliseconds(TimeSpan timeout)
        => (int)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 1d, int.MaxValue);

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset timestamp)
        => DateTimeOffset.FromUnixTimeMilliseconds(timestamp.ToUnixTimeMilliseconds());

    private static async Task AbortPendingTcpConnectAsync(Connection connection, Task connectTask)
    {
        if (!connectTask.IsCompleted)
        {
            try
            {
                connection.Cancel();
            }
            catch (Exception)
            {
                // Socket already closed.
            }

            try
            {
                await connectTask.WaitAsync(ConnectAbortTimeout).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connect task's failure is expected here and is reported through the caller's exception.
            }
        }
        else
        {
            // Observe the faulted/cancelled connect task so it never surfaces as an unobserved task exception.
            _ = connectTask.Exception;
            await CloseBoundedAsync(connection).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Closes the library connection on a background task and bounds the wait: lib60870's <c>Close()</c> joins its
    /// worker thread without a timeout, so a stuck socket must be aborted with <c>Cancel()</c> instead of blocking
    /// the caller (and shutdown) indefinitely.
    /// </summary>
    private static async Task CloseBoundedAsync(Connection connection)
    {
        Task closeTask = Task.Run(() =>
        {
            try
            {
                connection.Close();
            }
            catch (Exception)
            {
                // Best-effort: the connection may already be gone.
            }
        });

        try
        {
            await closeTask.WaitAsync(DisconnectTimeout).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
            // Fall through to abort below.
        }

        try
        {
            connection.Cancel();
        }
        catch (Exception)
        {
            // The socket is already unusable.
        }

        try
        {
            await closeTask.WaitAsync(ConnectAbortTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The close task is abandoned after the bounded wait; it has no remaining side effects to observe.
        }
    }

    private static IReadOnlyDictionary<string, object?> Fields(params (string Key, object? Value)[] pairs)
    {
        var fields = new Dictionary<string, object?>(pairs.Length, StringComparer.Ordinal);
        foreach ((string key, object? value) in pairs)
            fields[key] = value;
        return fields;
    }

    private sealed class Session
    {
        public Session(Connection connection)
        {
            Connection = connection;
        }

        public Connection Connection { get; }

        public object GiGate { get; } = new();

        public TaskCompletionSource StartDtTcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ClosedTcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource? GiTcs { get; private set; }

        public volatile bool FirstGiSampleDelivered;

        private int _closed;

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        /// <summary>Starts a new interrogation wait unless one is already pending.</summary>
        public bool TryBeginGi(out TaskCompletionSource completion)
        {
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (GiGate)
            {
                if (GiTcs is not null)
                    return false;

                GiTcs = completion;
                return true;
            }
        }

        /// <summary>Completes the pending interrogation (if any) and clears it so late responses are ignored.</summary>
        public void CompleteGi()
        {
            TaskCompletionSource? completion;
            lock (GiGate)
            {
                completion = GiTcs;
                GiTcs = null;
            }

            completion?.TrySetResult();
        }

        /// <summary>Faults the pending interrogation (if any) and clears it; continuations run outside the lock.</summary>
        public void FailGi(Exception exception)
        {
            TaskCompletionSource? completion;
            lock (GiGate)
            {
                completion = GiTcs;
                GiTcs = null;
            }

            completion?.TrySetException(exception);
        }

        /// <summary>Drops a timed-out or cancelled interrogation wait without faulting its task.</summary>
        public void AbandonGi(TaskCompletionSource completion)
        {
            lock (GiGate)
            {
                if (ReferenceEquals(GiTcs, completion))
                    GiTcs = null;
            }
        }

        public void MarkClosed()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
                ClosedTcs.TrySetResult();
        }
    }
}
