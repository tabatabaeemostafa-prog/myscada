using System.Globalization;
using System.Threading.Channels;
using lib60870;
using lib60870.CS101;
using lib60870.CS104;
using Scada.Core;

namespace Scada.Protocol.Iec104;

/// <summary>
/// Read-only IEC 60870-5-104 master for one configured client endpoint. It owns exactly one TCP connection,
/// performs exactly one general interrogation for the endpoint (not per signal), decodes every received ASDU
/// and information object with <see cref="Iec104ClientDecoder"/>, and never exposes any command/write surface.
/// </summary>
public sealed class Iec104EndpointClient : ISignalClient
{
    private const int ReceiveTimeoutMs = 1000;
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ConnectAbortTimeout = TimeSpan.FromSeconds(1);

    private readonly ClientEndpointConfiguration _endpoint;
    private readonly Iec104ConnectionOptions _options;
    private readonly IPhase0Log _log;
    private readonly TimeProvider _timeProvider;
    private readonly Iec104ClientDecoder _decoder;
    private readonly ClientSignalStateStore _stateStore = new();
    private readonly Channel<SignalSample> _channel;
    private readonly CancellationTokenSource _consumerCts = new();
    private readonly Task _consumerTask;
    private readonly Action<Iec104SequenceTraceEntry>? _sequenceTrace;
    private readonly object _gate = new();

    private Session? _session;
    private CommunicationState _state = CommunicationState.Disconnected;
    private bool _disposed;

    public Iec104EndpointClient(
        ClientEndpointConfiguration endpoint,
        Iec104ConnectionOptions options,
        IPhase0Log log,
        TimeProvider? timeProvider = null)
        : this(endpoint, options, log, timeProvider, sequenceTrace: null)
    {
    }

    internal Iec104EndpointClient(
        ClientEndpointConfiguration endpoint,
        Iec104ConnectionOptions options,
        IPhase0Log log,
        TimeProvider? timeProvider,
        Action<Iec104SequenceTraceEntry>? sequenceTrace)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _sequenceTrace = sequenceTrace;
        if (_endpoint.Signals is null || _endpoint.Signals.Count == 0)
            throw new ArgumentException("Endpoint must contain at least one signal.", nameof(endpoint));
        _options.Validate();
        _decoder = new Iec104ClientDecoder(_endpoint, _log);

        long capacity = Math.Max((long)_options.MaxQueuedSamples, ((long)_endpoint.Signals.Count * 4L) + 16L);
        int boundedCapacity = (int)Math.Min(capacity, int.MaxValue);
        _channel = Channel.CreateBounded<SignalSample>(new BoundedChannelOptions(boundedCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _consumerTask = Task.Run(ConsumeSamplesAsync);
    }

    public string EndpointId => _endpoint.EndpointId;

    /// <summary>
    /// Reason recorded on the <c>interrogation_sent</c> log for the GI of this connection. The console client
    /// sets <c>initial_connect</c> for the first connection and <c>reconnect</c> for later connections.
    /// </summary>
    public string InterrogationReason { get; init; } = "initial_connect";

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

    public IReadOnlyDictionary<ClientSignalAddressKey, ClientSignalSnapshot> OperationalStateSnapshot()
        => _stateStore.OperationalSnapshot();

    public IReadOnlyDictionary<ClientSignalAddressKey, ClientSignalSnapshot> TestStateSnapshot()
        => _stateStore.TestSnapshot();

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
            var connection = new Connection(_endpoint.Host, _endpoint.Port, apciParameters, alParameters)
            {
                Autostart = false,
                ConnectTimeout = ToMilliseconds(_options.ConnectTimeout),
                ReceiveTimeout = ReceiveTimeoutMs,
            };

            session = new Session(connection, apciParameters.W, apciParameters.T2);
            lock (_gate)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(Iec104EndpointClient));
                if (_session is not null)
                    throw new InvalidOperationException("The IEC 104 endpoint client already has an active or pending connection.");
                _session = session;
                sessionInstalled = true;
            }

            connection.SetConnectionHandler(OnConnectionEvent, session);
            connection.SetReceivedRawMessageHandler(OnRawMessage, session);
            if (_sequenceTrace is not null)
                connection.SetSentRawMessageHandler(OnRawMessageSent, session);
            _decoder.ResetSessionState();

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
                        $"TCP connection to {_endpoint.Host}:{_endpoint.Port} was not established within {_options.ConnectTimeout.TotalMilliseconds:F0}ms.");
                }
                catch (OperationCanceledException)
                {
                    await AbortPendingTcpConnectAsync(connection, connectTask).ConfigureAwait(false);
                    throw;
                }
                catch (Exception)
                {
                    await AbortPendingTcpConnectAsync(connection, connectTask).ConfigureAwait(false);
                    throw;
                }
            }

            try
            {
                connection.SendStartDT();
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to send STARTDT to {_endpoint.Host}:{_endpoint.Port}: {ex.Message}", ex);
            }

            try
            {
                await session.StartDtTcs.Task.WaitAsync(_options.StartDtTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(
                    $"STARTDT confirmation from {_endpoint.Host}:{_endpoint.Port} was not received within {_options.StartDtTimeout.TotalMilliseconds:F0}ms.");
            }

            bool notifyConnected = false;
            lock (_gate)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(Iec104EndpointClient));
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
            // Exactly one general interrogation per endpoint connection, for the endpoint's primary common address.
            session.Connection.SendInterrogationCommand(
                CauseOfTransmission.ACTIVATION,
                _decoder.InterrogationCommonAddress,
                qoi: 20);
            _log.Info("interrogation_sent", Fields(
                ("endpoint_id", _endpoint.EndpointId),
                ("common_address", _decoder.InterrogationCommonAddress),
                ("qoi", 20),
                ("reason", string.IsNullOrWhiteSpace(InterrogationReason) ? "initial_connect" : InterrogationReason),
                ("connection_id", session.ConnectionId),
                ("timestamp", _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture))));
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
                $"General interrogation did not terminate within {_options.GiTimeout.TotalMilliseconds:F0}ms (ca={_decoder.InterrogationCommonAddress}).");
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
            }
        }
        catch (Exception)
        {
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

    private bool OnRawMessage(object parameter, byte[] message, int messageSize)
    {
        if (parameter is not Session session)
            return true;

        try
        {
            if (message is null || messageSize < 2 || messageSize > message.Length)
                return true;

            if (message[0] != 0x68)
                return true;

            int apduLength = message[1];
            int totalLength = apduLength + 2;
            if (apduLength < 4 || totalLength > messageSize || messageSize < 6)
            {
                _log.Warn("decode_failed", Fields(
                    ("reason", "invalid_apci_length"),
                    ("apdu_length", apduLength),
                    ("message_size", messageSize)));
                return true;
            }

            // The raw callback is observation-only: it must always return true so lib60870's checkMessage()
            // still validates/updates sequence numbers, confirms received I-frames (S-frame on W or T2) and
            // enforces T1/T2/T3. U and S frames therefore continue through the library unchanged.
            bool isIFrame = (message[2] & 0x01) == 0;
            if (!isIFrame)
            {
                TraceFrame(session, "rx", message, messageSize);
                return true;
            }

            TraceFrame(session, "rx", message, messageSize);

            // lib60870's checkMessage() will reject a sequence mismatch and close the connection. Do not
            // deliver an out-of-order/duplicate ASDU to the application before that rejection.
            int frameSendSequenceNumber = ((message[3] << 8) + (message[2] & 0xFE)) / 2;
            int expectedReceiveSequenceNumber = session.Connection.ReceiveSequenceNumber;
            if (frameSendSequenceNumber != expectedReceiveSequenceNumber)
            {
                _log.Warn("decode_failed", Fields(
                    ("reason", "sequence_mismatch"),
                    ("expected_receive_sequence_number", expectedReceiveSequenceNumber),
                    ("actual_receive_sequence_number", frameSendSequenceNumber)));
                return true;
            }

            int asduLength = apduLength - 4;
            if (asduLength < 6)
            {
                _log.Warn("decode_failed", Fields(
                    ("reason", "invalid_apci_length"),
                    ("apdu_length", apduLength),
                    ("message_size", messageSize)));
                return true;
            }

            DateTimeOffset receiveTimestamp = TruncateToMilliseconds(_timeProvider.GetUtcNow());
            ClientAsduDecodeResult result = _decoder.DecodeAsdu(
                message.AsSpan(6, asduLength),
                receiveTimestamp);

            foreach (DecodedClientUpdate update in result.TestSamples)
            {
                _stateStore.RecordTest(_endpoint.EndpointId, update);
            }

            foreach (DecodedClientUpdate update in result.Samples)
            {
                _stateStore.RecordOperational(_endpoint.EndpointId, update);
                if (!_channel.Writer.TryWrite(update.Sample))
                {
                    bool disposed;
                    lock (_gate)
                        disposed = _disposed;
                    _log.Warn("sample_dropped", Fields(
                        ("reason", disposed ? "disposed" : "queue_full"),
                        ("signal_id", update.Signal.SignalId),
                        ("type_id", update.Signal.AcceptedTypeIds.Count > 0 ? update.Signal.AcceptedTypeIds[0] : 0)));
                }
            }

            if (result.GiStatus == GiResponseStatus.ActivationConfirmed)
            {
                _log.Info("gi_confirmed", Fields(("ca", _decoder.InterrogationCommonAddress)));
            }
            else if (result.GiStatus == GiResponseStatus.ActivationTerminated)
            {
                _log.Info("gi_terminated", Fields(("ca", _decoder.InterrogationCommonAddress)));
                session.CompleteGi();
            }
            else if (result.GiStatus == GiResponseStatus.Failed)
            {
                session.FailGi(new InvalidOperationException(
                    $"General interrogation was negatively answered ({result.GiFailureReason ?? "negative_response"}, ca={_decoder.InterrogationCommonAddress})."));
            }

            // Our strict decoder consumed the payload once; the library still validates the APCI header and
            // updates its protocol state. No ASDUReceivedHandler is registered, so the ASDU is not delivered twice.
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("raw_message_handler_failed", ex, Fields(("detail", ex.Message)));
            // Never suppress lib60870 protocol processing from an application callback.
            return true;
        }
    }

    private bool OnRawMessageSent(object parameter, byte[] message, int messageSize)
    {
        if (parameter is Session session)
            TraceFrame(session, "tx", message, messageSize);
        return true;
    }

    private void TraceFrame(Session session, string direction, byte[] message, int messageSize)
    {
        if (_sequenceTrace is null || message is null || messageSize < 6 || messageSize > message.Length)
            return;

        try
        {
            string frameType;
            int frameSendSequenceNumber;
            int frameReceiveSequenceNumber;
            if ((message[2] & 0x01) == 0)
            {
                frameType = "I";
                frameSendSequenceNumber = ((message[3] << 8) + (message[2] & 0xFE)) / 2;
                frameReceiveSequenceNumber = ((message[5] << 8) + (message[4] & 0xFE)) / 2;
            }
            else if ((message[2] & 0x03) == 0x01)
            {
                frameType = "S";
                frameSendSequenceNumber = -1;
                frameReceiveSequenceNumber = ((message[5] << 8) + (message[4] & 0xFE)) / 2;
            }
            else
            {
                return;
            }

            DateTimeOffset timestamp = _timeProvider.GetUtcNow();
            Iec104SequenceTraceEntry entry;
            lock (session.TraceGate)
            {
                bool isOutgoingI = direction == "tx" && frameType == "I";
                bool isOutgoingS = direction == "tx" && frameType == "S";

                // send_sequence_number/receive_sequence_number use the local connection view:
                // - outgoing I: N(S)/N(R) carried on the wire;
                // - incoming I: local N(S) and the received frame N(S) (the local N(R) before checkMessage);
                // - S frames: local N(S) (if any) and the local N(R) confirmed/carried by the frame.
                int sendSequenceNumber;
                int receiveSequenceNumber;
                if (direction == "rx" && frameType == "I")
                {
                    sendSequenceNumber = session.Connection.SendSequenceNumber;
                    receiveSequenceNumber = frameSendSequenceNumber;
                }
                else if (direction == "tx" && frameType == "I")
                {
                    sendSequenceNumber = frameSendSequenceNumber;
                    receiveSequenceNumber = frameReceiveSequenceNumber;
                }
                else
                {
                    sendSequenceNumber = session.Connection.SendSequenceNumber;
                    receiveSequenceNumber = session.Connection.ReceiveSequenceNumber;
                }

                if (direction == "rx" && frameType == "I" &&
                    frameSendSequenceNumber == session.Connection.ReceiveSequenceNumber)
                {
                    session.TraceUnconfirmedIFrames++;
                    session.TraceFirstUnconfirmedAt ??= timestamp;
                }

                string reason = "none";
                if (isOutgoingS)
                {
                    if (session.TraceUnconfirmedIFrames >= session.TraceW)
                        reason = "W";
                    else if (session.TraceUnconfirmedIFrames > 0 &&
                             session.TraceFirstUnconfirmedAt is DateTimeOffset first &&
                             timestamp - first >= TimeSpan.FromSeconds(session.TraceT2Seconds))
                        reason = "T2";
                    else if (session.TraceUnconfirmedIFrames > 0)
                        reason = "connection_close";
                    else
                        reason = "other";
                }

                if (isOutgoingI || isOutgoingS)
                {
                    session.TraceLastConfirmedReceiveSequenceNumber = receiveSequenceNumber;
                    session.TraceUnconfirmedIFrames = 0;
                    session.TraceFirstUnconfirmedAt = null;
                }

                entry = new Iec104SequenceTraceEntry(
                    timestamp,
                    session.ConnectionId,
                    direction,
                    frameType,
                    sendSequenceNumber,
                    receiveSequenceNumber,
                    session.TraceLastConfirmedReceiveSequenceNumber,
                    session.TraceUnconfirmedIFrames,
                    isOutgoingS,
                    reason);
            }

            _sequenceTrace(entry);
        }
        catch (Exception ex)
        {
            _log.Error("sequence_trace_failed", ex, Fields(("detail", ex.Message)));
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
                _log.Info("stopdt_confirmed", Fields(("host", _endpoint.Host), ("port", _endpoint.Port)));
                break;
        }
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
                throw new ObjectDisposedException(nameof(Iec104EndpointClient));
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
            }

            try
            {
                await connectTask.WaitAsync(ConnectAbortTimeout).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }
        else
        {
            _ = connectTask.Exception;
            await CloseBoundedAsync(connection).ConfigureAwait(false);
        }
    }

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
            }
        });

        try
        {
            await closeTask.WaitAsync(DisconnectTimeout).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
        }

        try
        {
            connection.Cancel();
        }
        catch (Exception)
        {
        }

        try
        {
            await closeTask.WaitAsync(ConnectAbortTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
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
        public Session(Connection connection, int traceW, int traceT2Seconds)
        {
            Connection = connection;
            TraceW = traceW;
            TraceT2Seconds = traceT2Seconds;
        }

        public Connection Connection { get; }

        public string ConnectionId { get; } = Guid.NewGuid().ToString("N");

        public object TraceGate { get; } = new();

        public int TraceW { get; }

        public int TraceT2Seconds { get; }

        public int TraceLastConfirmedReceiveSequenceNumber { get; set; }

        public int TraceUnconfirmedIFrames { get; set; }

        public DateTimeOffset? TraceFirstUnconfirmedAt { get; set; }

        public object GiGate { get; } = new();

        public TaskCompletionSource StartDtTcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ClosedTcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource? GiTcs { get; private set; }

        private int _closed;

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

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
