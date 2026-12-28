using System.Net;
using System.Net.Sockets;
using lib60870.CS101;
using lib60870.CS104;
using Scada.Core;
using ValueType = Scada.Core.ValueType;

namespace Scada.Protocol.Iec104;

/// <summary>Immutable current value of the simulated phase-0 signal.</summary>
public sealed record SignalSnapshot(SignalValue Value, SignalQuality Quality, DateTimeOffset SourceTimestamp);

/// <summary>
/// Read-only IEC 60870-5-104 outstation (server) wrapping <see cref="Server"/> for one configured point.
/// Only station general interrogation (C_IC_NA_1, COT ACTIVATION, QOI 20, not a test message) is answered.
/// ASDUs routed to the registered ASDU handler are recorded (bounded history) and rejected without confirmation,
/// echo or state change. Note that lib60870 2.3.0 itself answers a few frame types before calling any handler
/// (negative UNKNOWN_CAUSE_OF_TRANSMISSION for an unexpected COT on types 100..103/105, and a positive
/// ACTIVATION_CON echo for C_TS_TA_1 / type 107 when its COT is not ACTIVATION); those library replies never
/// reach this class, never change process state and are documented in docs/plans/phase-0-architecture.md.
/// Spontaneous values are emitted only to an active client.
/// </summary>
public sealed class Iec104SignalServer : IDisposable
{
    private const byte StationInterrogationQualifier = 20;
    private const int MaxRecordedInboundTypeIds = 64;
    private const long AlwaysLogFirstRejections = 20;
    private const long RejectionLogEveryNth = 100;

    private readonly PointConfiguration _point;
    private readonly IPhase0Log _log;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly object _sendGate = new();
    private readonly object _inboundGate = new();
    private readonly Queue<int> _inboundTypeIds = new();

    private Server? _server;
    private volatile bool _running;
    private string _bindAddress = "127.0.0.1";
    private int _port = 2404;
    private IMasterConnection? _activeConnection;
    private SignalSnapshot _current;
    private long _version;
    private long _interrogationCount;
    private long _rejectedAsduCount;

    public Iec104SignalServer(PointConfiguration point, IPhase0Log log, TimeProvider? timeProvider = null)
    {
        _point = point ?? throw new ArgumentNullException(nameof(point));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (!IsSupportedPoint(_point))
            throw new ArgumentException("Point must be TypeId 30/Digital or TypeId 36/Analog with a valid address.", nameof(point));

        SignalValue initialValue = _point.ValueType == ValueType.Digital
            ? SignalValue.FromDigital(false)
            : SignalValue.FromAnalog(0d);
        _current = new SignalSnapshot(initialValue, SignalQuality.Good, TruncateToMilliseconds(_timeProvider.GetUtcNow()));
    }

    public bool IsRunning => _running;

    /// <summary>Number of currently open TCP connections on the active server instance (0 while stopped).</summary>
    public int OpenConnections
    {
        get
        {
            Server? server;
            lock (_gate)
                server = _server;
            return server?.OpenConnections ?? 0;
        }
    }

    public SignalSnapshot Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    /// <summary>Count of valid station interrogations answered since the instance was created.</summary>
    public long InterrogationCount => Interlocked.Read(ref _interrogationCount);

    /// <summary>
    /// Bounded snapshot of the most recent inbound ASDU TypeIDs rejected by the ASDU handler (read-only
    /// test/observability hook). The history keeps at most <see cref="MaxRecordedInboundTypeIds"/> entries.
    /// </summary>
    public IReadOnlyCollection<int> ReceivedInboundTypeIds
    {
        get
        {
            lock (_inboundGate)
                return _inboundTypeIds.ToArray();
        }
    }

    /// <summary>Starts listening on the given IPv4 address and port. A stopped server can be started again.</summary>
    public void Start(string bindAddress, int port)
    {
        if (string.IsNullOrWhiteSpace(bindAddress) ||
            !IPAddress.TryParse(bindAddress, out IPAddress? address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Bind address must be a valid IPv4 address (for example 127.0.0.1).", nameof(bindAddress));
        }

        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");

        lock (_gate)
        {
            if (_server is not null)
                throw new InvalidOperationException("The IEC 104 signal server is already running.");

            // The library Server cannot be restarted after Stop (its accept thread/listening socket are single-use),
            // so every Start creates a fresh Server instance. This also makes the scripted outage/restore cycle clean.
            var server = new Server();
            server.MaxOpenConnections = 1;
            server.ServerMode = ServerMode.SINGLE_REDUNDANCY_GROUP;
            server.EnqueueMode = EnqueueMode.REMOVE_OLDEST;
            server.MaxQueueSize = 16;
            server.SetLocalAddress(bindAddress);
            server.SetLocalPort(port);
            server.SetInterrogationHandler(HandleInterrogation, null);
            server.SetASDUHandler(HandleOtherAsdu, null);
            server.SetConnectionEventHandler(HandleConnectionEvent, null);

            try
            {
                server.Start();
            }
            catch
            {
                try
                {
                    server.Stop();
                }
                catch (Exception)
                {
                    // Best-effort cleanup of a listener whose Bind/Listen failed.
                }

                throw;
            }

            _server = server;
            _activeConnection = null;
            _bindAddress = bindAddress;
            _port = port;
            _running = true;
        }

        _log.Info("server_started", Fields(
            ("bind", bindAddress),
            ("port", port),
            ("ca", _point.CommonAddress),
            ("ioa", _point.InformationObjectAddress),
            ("type_id", _point.TypeId)));
    }

    /// <summary>Stops listening and closes all open connections. Safe to call when already stopped.</summary>
    public void Stop()
    {
        Server? server;
        string bindAddress;
        int port;
        lock (_gate)
        {
            server = _server;
            _server = null;
            _activeConnection = null;
            _running = false;
            bindAddress = _bindAddress;
            port = _port;
        }

        if (server is null)
            return;

        try
        {
            server.Stop();
        }
        catch (Exception ex)
        {
            _log.Warn("server_stop_failed", Fields(("error_type", ex.GetType().Name), ("detail", ex.Message)));
        }

        _log.Info("server_stopped", Fields(
            ("bind", bindAddress),
            ("port", port)));
    }

    /// <summary>
    /// Updates the current signal value. If a client connection is active, a spontaneous (COT=3) ASDU is sent
    /// immediately, even when the value itself is unchanged. While no client is active only the current value is updated.
    /// </summary>
    public void SetSignal(SignalValue value, SignalQuality quality, DateTimeOffset sourceTimestamp)
    {
        if (value.Type != _point.ValueType)
            throw new ArgumentException($"Value type '{value.Type}' does not match point type '{_point.ValueType}'.", nameof(value));

        if (value.Type == ValueType.Analog &&
            (!double.IsFinite(value.Analog) || !float.IsFinite((float)value.Analog)))
            throw new ArgumentException("Analog value must be a finite number representable as an IEC 104 short float.", nameof(value));

        var snapshot = new SignalSnapshot(value, quality, sourceTimestamp.ToUniversalTime());
        bool hasActiveConnection;

        lock (_gate)
        {
            _current = snapshot;
            _version++;
            hasActiveConnection = _activeConnection is not null && _server is not null;
        }

        _log.Info("signal_changed", Fields(
            ("type", value.Type.ToString()),
            ("value", value.ToDisplayString()),
            ("quality", quality.ToDisplayString()),
            ("source_timestamp", snapshot.SourceTimestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)),
            ("ca", _point.CommonAddress),
            ("ioa", _point.InformationObjectAddress)));

        if (!hasActiveConnection)
            return;

        // Serialize with the interrogation response so spontaneous ASDU order always follows value order, and
        // re-read the latest value under _sendGate so a delayed sender can never emit an older value last.
        lock (_sendGate)
        {
            Server? server;
            IMasterConnection? connection;
            SignalSnapshot latest;
            lock (_gate)
            {
                server = _server;
                connection = _activeConnection;
                latest = _current;
            }

            if (server is null || connection is null || !_running)
                return;

            try
            {
                ApplicationLayerParameters alParams = server.GetApplicationLayerParameters() ?? new ApplicationLayerParameters();
                ASDU asdu = Iec104AsduMapper.CreateSampleAsdu(
                    alParams,
                    _point,
                    latest.Value,
                    latest.Quality,
                    latest.SourceTimestamp,
                    CauseOfTransmission.SPONTANEOUS);
                connection.SendASDU(asdu);
            }
            catch (Exception ex)
            {
                // The active client went away between the snapshot and the send: forget it until the next interrogation.
                lock (_gate)
                {
                    if (ReferenceEquals(_activeConnection, connection))
                        _activeConnection = null;
                }

                _log.Warn("spontaneous_send_failed", Fields(("error_type", ex.GetType().Name), ("detail", ex.Message)));
            }
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private bool HandleInterrogation(object parameter, IMasterConnection connection, ASDU asdu, byte qoi)
    {
        if (asdu is null || connection is null)
            return true;

        try
        {
            // lib60870 routes some other command types (notably C_RP_NA_1 / type 105 with COT ACTIVATION) into this
            // interrogation callback and also passes DEACTIVATION frames here, so validate the whole frame rather
            // than trusting that this callback only carries a station interrogation activation.
            bool validInterrogation =
                asdu.TypeId == TypeID.C_IC_NA_1 &&
                asdu.Cot == CauseOfTransmission.ACTIVATION &&
                !asdu.IsTest &&
                !asdu.IsNegative &&
                asdu.Ca == _point.CommonAddress &&
                qoi == StationInterrogationQualifier;

            if (!validInterrogation)
            {
                _log.Warn("interrogation_rejected", Fields(
                    ("type_id", (int)asdu.TypeId),
                    ("cot", asdu.Cot.ToString()),
                    ("is_test", asdu.IsTest),
                    ("negative", asdu.IsNegative),
                    ("ca", asdu.Ca),
                    ("expected_ca", _point.CommonAddress),
                    ("qoi", qoi),
                    ("expected_qoi", StationInterrogationQualifier)));
                return true;
            }

            lock (_sendGate)
            {
                SignalSnapshot snapshot;
                long versionAtSnapshot;
                lock (_gate)
                {
                    // Register the connection before answering so a concurrent SetSignal never gets lost.
                    _activeConnection = connection;
                    snapshot = _current;
                    versionAtSnapshot = _version;
                }

                try
                {
                    ApplicationLayerParameters alParams = connection.GetApplicationLayerParameters() ?? new ApplicationLayerParameters();
                    ASDU sampleAsdu = Iec104AsduMapper.CreateSampleAsdu(
                        alParams,
                        _point,
                        snapshot.Value,
                        snapshot.Quality,
                        snapshot.SourceTimestamp,
                        CauseOfTransmission.INTERROGATED_BY_STATION);

                    connection.SendACT_CON(asdu, false);
                    connection.SendASDU(sampleAsdu);
                    connection.SendACT_TERM(asdu);

                    Interlocked.Increment(ref _interrogationCount);
                    _log.Info("interrogation_handled", Fields(
                        ("ca", asdu.Ca),
                        ("qoi", qoi),
                        ("ioa", _point.InformationObjectAddress),
                        ("value", snapshot.Value.ToDisplayString()),
                        ("quality", snapshot.Quality.ToDisplayString())));

                    // If SetSignal updated the value while the interrogation response was being written, push the
                    // latest value now so the master does not remain on the stale interrogation snapshot.
                    SignalSnapshot latest;
                    bool changed;
                    lock (_gate)
                    {
                        latest = _current;
                        changed = _version != versionAtSnapshot;
                    }

                    if (changed)
                    {
                        ASDU followUp = Iec104AsduMapper.CreateSampleAsdu(
                            alParams,
                            _point,
                            latest.Value,
                            latest.Quality,
                            latest.SourceTimestamp,
                            CauseOfTransmission.SPONTANEOUS);
                        connection.SendASDU(followUp);
                    }
                }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_activeConnection, connection))
                            _activeConnection = null;
                    }

                    _log.Error("interrogation_failed", ex, Fields(("ca", asdu.Ca), ("qoi", qoi)));
                }
            }
        }
        catch (Exception)
        {
            // Library callbacks must never observe an exception escaping from application code.
        }

        return true;
    }

    private bool HandleOtherAsdu(object parameter, IMasterConnection connection, ASDU asdu)
    {
        if (asdu is null)
            return true;

        try
        {
            int typeId = (int)asdu.TypeId;
            long total = Interlocked.Increment(ref _rejectedAsduCount);
            RecordInboundTypeId(typeId);

            // Rejections are bounded in memory and throttled in the log so a hostile peer cannot grow either without
            // limit; the first rejections and every 100th afterwards are always written.
            if (total <= AlwaysLogFirstRejections || (total % RejectionLogEveryNth) == 0)
            {
                _log.Warn("inbound_asdu_rejected", Fields(
                    ("type_id", typeId),
                    ("cot", asdu.Cot.ToString()),
                    ("ca", asdu.Ca),
                    ("is_negative", asdu.IsNegative),
                    ("read_only", true),
                    ("rejected_total", total)));
            }
        }
        catch (Exception)
        {
            // A reject path must never throw back into the library callback thread.
        }

        return true;
    }

    private void RecordInboundTypeId(int typeId)
    {
        lock (_inboundGate)
        {
            _inboundTypeIds.Enqueue(typeId);
            while (_inboundTypeIds.Count > MaxRecordedInboundTypeIds)
                _inboundTypeIds.Dequeue();
        }
    }

    private void HandleConnectionEvent(object parameter, ClientConnection connection, ClientConnectionEvent eventType)
    {
        switch (eventType)
        {
            case ClientConnectionEvent.ACTIVE:
                lock (_gate)
                    _activeConnection = connection;
                break;

            case ClientConnectionEvent.INACTIVE:
            case ClientConnectionEvent.CLOSED:
                lock (_gate)
                {
                    if (ReferenceEquals(_activeConnection, connection))
                        _activeConnection = null;
                }

                break;
        }
    }

    private static bool IsSupportedPoint(PointConfiguration point)
    {
        bool supportedType =
            (point.TypeId == PointCatalog.DigitalTypeId && point.ValueType == ValueType.Digital) ||
            (point.TypeId == PointCatalog.AnalogTypeId && point.ValueType == ValueType.Analog);

        return supportedType &&
               point.CommonAddress is >= 1 and <= 65535 &&
               point.InformationObjectAddress is >= 0 and <= 0xFF_FFFF;
    }

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset timestamp)
        => DateTimeOffset.FromUnixTimeMilliseconds(timestamp.ToUnixTimeMilliseconds());

    private static IReadOnlyDictionary<string, object?> Fields(params (string Key, object? Value)[] pairs)
    {
        var fields = new Dictionary<string, object?>(pairs.Length, StringComparer.Ordinal);
        foreach ((string key, object? value) in pairs)
            fields[key] = value;
        return fields;
    }
}
