using System.Net;
using System.Net.Sockets;
using lib60870.CS101;
using lib60870.CS104;
using Scada.Core;
using ValueType = Scada.Core.ValueType;

namespace Scada.Protocol.Iec104;

/// <summary>One configured IEC 104 point served by <see cref="Iec104StationServer"/>.</summary>
public sealed record StationPoint(PointConfiguration Point, bool Enabled);

/// <summary>Current value of one station point, ready to be encoded into an ASDU.</summary>
public sealed record StationSignalValue(
    PointConfiguration Point,
    SignalValue Value,
    SignalQuality Quality,
    DateTimeOffset SourceTimestamp);

/// <summary>
/// Read-only IEC 60870-5-104 outstation (server) for a configurable set of points (TypeID 30 Digital and
/// TypeID 36 Analog). General interrogation returns every enabled point of the requested common address in
/// chunked multi-object ASDUs; every value/quality change of an enabled point is pushed as a spontaneous
/// (COT=3) ASDU once a client has registered through a general interrogation.
/// Only C_IC_NA_1 (COT ACTIVATION, QOI 20, not a test) is answered; every other inbound ASDU is recorded in a
/// bounded history and rejected without confirmation, echo or state change (lib60870's own automatic replies
/// for a few unexpected COT/type combinations are documented in docs/decisions/ADR-0002-iec104-library.md).
/// One client at a time (MaxOpenConnections = 1), matching the phase-0 constraint.
/// </summary>
public sealed class Iec104StationServer : IDisposable
{
    private const byte StationInterrogationQualifier = 20;
    private const int MaxRecordedInboundTypeIds = 64;
    private const long AlwaysLogFirstRejections = 20;
    private const long RejectionLogEveryNth = 100;
    private const int MaxInformationObjectAddress = 0xFF_FFFF;

    private readonly Dictionary<PointKey, StationPoint> _points;
    private readonly HashSet<int> _configuredCommonAddresses;
    private readonly IPhase0Log _log;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly object _sendGate = new();
    private readonly object _inboundGate = new();
    private readonly Queue<int> _inboundTypeIds = new();

    private Dictionary<PointKey, StationSignalValue> _values;
    private Server? _server;
    private volatile bool _running;
    private string _bindAddress = "127.0.0.1";
    private int _port = 2404;
    private IMasterConnection? _activeConnection;
    private long _interrogationCount;
    private long _rejectedAsduCount;

    public Iec104StationServer(IEnumerable<StationPoint> points, IPhase0Log log, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _timeProvider = timeProvider ?? TimeProvider.System;

        _points = new Dictionary<PointKey, StationPoint>();
        _configuredCommonAddresses = new HashSet<int>();
        foreach (StationPoint? stationPoint in points)
        {
            if (stationPoint is null)
                throw new ArgumentException("Station point must not be null.", nameof(points));

            PointConfiguration point = stationPoint.Point ?? throw new ArgumentException("Station point configuration must not be null.", nameof(points));
            ValidatePoint(point);

            var key = new PointKey(point.CommonAddress, point.InformationObjectAddress);
            if (_points.ContainsKey(key))
                throw new ArgumentException(
                    $"Duplicate station point address: signalId='{point.SignalId}', ca={point.CommonAddress}, ioa={point.InformationObjectAddress}, typeId={point.TypeId}.",
                    nameof(points));

            _points.Add(key, stationPoint);
            _configuredCommonAddresses.Add(point.CommonAddress);
        }

        DateTimeOffset now = TruncateToMilliseconds(_timeProvider.GetUtcNow());
        _values = new Dictionary<PointKey, StationSignalValue>(_points.Count);
        foreach (KeyValuePair<PointKey, StationPoint> entry in _points)
        {
            SignalValue initial = entry.Value.Point.ValueType == ValueType.Digital
                ? SignalValue.FromDigital(false)
                : SignalValue.FromAnalog(0d);
            _values[entry.Key] = new StationSignalValue(entry.Value.Point, initial, SignalQuality.Good, now);
        }
    }

    public bool IsRunning => _running;

    public int ConfiguredPointCount => _points.Count;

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

    /// <summary>Count of valid station interrogations answered since the instance was created.</summary>
    public long InterrogationCount => Interlocked.Read(ref _interrogationCount);

    /// <summary>Bounded snapshot of the most recent inbound ASDU TypeIDs rejected by the ASDU handler.</summary>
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
                throw new InvalidOperationException("The IEC 104 station server is already running.");

            // The library Server cannot be restarted after Stop (its accept thread/listening socket are single-use),
            // so every Start creates a fresh Server instance.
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

        _log.Info("station_started", Fields(
            ("bind", bindAddress),
            ("port", port),
            ("points", _points.Count),
            ("enabled_points", _points.Values.Count(p => p.Enabled))));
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
            _log.Warn("station_stop_failed", Fields(("error_type", ex.GetType().Name), ("detail", ex.Message)));
        }

        _log.Info("station_stopped", Fields(("bind", bindAddress), ("port", port)));
    }

    /// <summary>
    /// Replaces the value map (for example after a configuration/state reload) without sending any spontaneous
    /// data. Unknown points are ignored; every configured point keeps its previous value unless a replacement is given.
    /// </summary>
    public void ReplaceAll(IEnumerable<StationSignalValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        // Take the send gate so ReplaceAll cannot interleave with an interrogation snapshot being written.
        lock (_sendGate)
        {
            lock (_gate)
            {
                foreach (StationSignalValue value in values)
                {
                    if (value is null)
                        continue;

                    StationSignalValue normalized = Normalize(value);
                    _values[new PointKey(normalized.Point.CommonAddress, normalized.Point.InformationObjectAddress)] = normalized;
                }
            }
        }
    }

    /// <summary>
    /// Updates one point and, when an active client connection is registered, sends a spontaneous (COT=3) ASDU.
    /// A change of a disabled point is stored for a future interrogation but never transmitted.
    /// </summary>
    public void PublishChange(StationSignalValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        StationSignalValue normalized = Normalize(value);
        var key = new PointKey(normalized.Point.CommonAddress, normalized.Point.InformationObjectAddress);

        // Serialize the value update with interrogation snapshots and with other spontaneous sends. If a GI is in
        // progress the update waits, then sends exactly one spontaneous ASDU after the GI response; if the update wins
        // the race the GI snapshot already contains the new value.
        lock (_sendGate)
        {
            bool sendSpontaneous;
            lock (_gate)
            {
                _values[key] = normalized;
                // The library does not raise ACTIVE for the first STARTDT, so the active connection is registered by
                // the interrogation handler. Before the first interrogation the value waits for the GI snapshot.
                sendSpontaneous = _activeConnection is not null && _server is not null && _points[key].Enabled;
            }

            _log.Info("station_signal_changed", Fields(
                ("signal_id", normalized.Point.SignalId.ToString()),
                ("type_id", normalized.Point.TypeId),
                ("ca", normalized.Point.CommonAddress),
                ("ioa", normalized.Point.InformationObjectAddress),
                ("value", normalized.Value.ToDisplayString()),
                ("quality", normalized.Quality.ToDisplayString()),
                ("spontaneous", sendSpontaneous)));

            if (!sendSpontaneous)
                return;

            Server? server;
            IMasterConnection? connection;
            StationSignalValue latest;
            bool enabled;
            lock (_gate)
            {
                server = _server;
                connection = _activeConnection;
                latest = _values.TryGetValue(key, out StationSignalValue? stored) ? stored : normalized;
                enabled = _points[key].Enabled;
            }

            if (server is null || connection is null || !_running || !enabled)
                return;

            try
            {
                ApplicationLayerParameters alParams = server.GetApplicationLayerParameters() ?? new ApplicationLayerParameters();
                ASDU asdu = Iec104AsduMapper.CreateStationAsdu(
                    alParams,
                    latest.Point.CommonAddress,
                    [latest],
                    startIndex: 0,
                    CauseOfTransmission.SPONTANEOUS,
                    out _);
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
            // interrogation callback and also passes DEACTIVATION frames here, so validate the whole frame.
            bool validInterrogation =
                asdu.TypeId == TypeID.C_IC_NA_1 &&
                asdu.Cot == CauseOfTransmission.ACTIVATION &&
                !asdu.IsTest &&
                !asdu.IsNegative &&
                qoi == StationInterrogationQualifier &&
                _configuredCommonAddresses.Contains(asdu.Ca);

            if (!validInterrogation)
            {
                _log.Warn("interrogation_rejected", Fields(
                    ("type_id", (int)asdu.TypeId),
                    ("cot", asdu.Cot.ToString()),
                    ("is_test", asdu.IsTest),
                    ("negative", asdu.IsNegative),
                    ("ca", asdu.Ca),
                    ("qoi", qoi),
                    ("expected_qoi", StationInterrogationQualifier)));
                return true;
            }

            lock (_sendGate)
            {
                int commonAddress = asdu.Ca;
                Dictionary<PointKey, StationSignalValue> snapshot;
                lock (_gate)
                {
                    // Register the connection before answering so a concurrent PublishChange never gets lost.
                    // PublishChange also takes _sendGate, so no value can change while this snapshot is being sent;
                    // any change that arrives during the GI is sent once as spontaneous after the response.
                    _activeConnection = connection;
                    snapshot = new Dictionary<PointKey, StationSignalValue>(_values);
                }

                try
                {
                    ApplicationLayerParameters alParams = connection.GetApplicationLayerParameters() ?? new ApplicationLayerParameters();
                    connection.SendACT_CON(asdu, false);
                    int sentObjects = SendSnapshot(connection, alParams, commonAddress, snapshot, CauseOfTransmission.INTERROGATED_BY_STATION);
                    connection.SendACT_TERM(asdu);

                    Interlocked.Increment(ref _interrogationCount);
                    _log.Info("interrogation_handled", Fields(
                        ("ca", commonAddress),
                        ("qoi", qoi),
                        ("objects", sentObjects)));
                }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_activeConnection, connection))
                            _activeConnection = null;
                    }

                    _log.Error("interrogation_failed", ex, Fields(("ca", commonAddress), ("qoi", qoi)));
                }
            }
        }
        catch (Exception)
        {
            // Library callbacks must never observe an exception escaping from application code.
        }

        return true;
    }

    private int SendSnapshot(
        IMasterConnection connection,
        ApplicationLayerParameters alParams,
        int commonAddress,
        IReadOnlyDictionary<PointKey, StationSignalValue> values,
        CauseOfTransmission cot)
    {
        // Group by TypeID (30 before 36) and sort by IOA so the GI response is deterministic; one ASDU has a
        // single CA and a single TypeID, and large configurations are chunked by the library's ASDU size limit.
        var items = new List<StationSignalValue>();
        foreach (KeyValuePair<PointKey, StationPoint> entry in _points)
        {
            if (!entry.Value.Enabled || entry.Value.Point.CommonAddress != commonAddress)
                continue;

            if (values.TryGetValue(entry.Key, out StationSignalValue? value))
                items.Add(value);
        }

        items.Sort(static (left, right) =>
        {
            int byType = left.Point.TypeId.CompareTo(right.Point.TypeId);
            return byType != 0
                ? byType
                : left.Point.InformationObjectAddress.CompareTo(right.Point.InformationObjectAddress);
        });

        // One ASDU carries exactly one TypeID, so send each TypeID group separately and chunk within it.
        int index = 0;
        while (index < items.Count)
        {
            int typeId = items[index].Point.TypeId;
            int groupEnd = index;
            while (groupEnd < items.Count && items[groupEnd].Point.TypeId == typeId)
                groupEnd++;

            List<StationSignalValue> group = items.GetRange(index, groupEnd - index);
            int groupIndex = 0;
            while (groupIndex < group.Count)
            {
                ASDU asdu = Iec104AsduMapper.CreateStationAsdu(alParams, commonAddress, group, groupIndex, cot, out int added);
                connection.SendASDU(asdu);
                groupIndex += added;
            }

            index = groupEnd;
        }

        return items.Count;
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

    private StationSignalValue Normalize(StationSignalValue value)
    {
        PointConfiguration point = value.Point ?? throw new ArgumentException("Station signal point configuration must not be null.", nameof(value));
        var key = new PointKey(point.CommonAddress, point.InformationObjectAddress);
        if (!_points.TryGetValue(key, out StationPoint? configured))
            throw new ArgumentException(
                $"Unknown station point: signalId='{point.SignalId}', ca={point.CommonAddress}, ioa={point.InformationObjectAddress}, typeId={point.TypeId}.",
                nameof(value));

        PointConfiguration expected = configured.Point;
        if (point.TypeId != expected.TypeId || point.ValueType != expected.ValueType || point.SignalId != expected.SignalId)
            throw new ArgumentException(
                $"Station point does not match the configuration: signalId='{point.SignalId}', ca={point.CommonAddress}, ioa={point.InformationObjectAddress}, typeId={point.TypeId}.",
                nameof(value));

        if (value.Value.Type != expected.ValueType)
            throw new ArgumentException(
                $"Value type '{value.Value.Type}' does not match point type '{expected.ValueType}' (signalId='{expected.SignalId}', ca={expected.CommonAddress}, ioa={expected.InformationObjectAddress}, typeId={expected.TypeId}).",
                nameof(value));

        if (value.Value.Type == ValueType.Analog &&
            (!double.IsFinite(value.Value.Analog) || !float.IsFinite((float)value.Value.Analog)))
            throw new ArgumentException(
                $"Analog value must be a finite short float (signalId='{expected.SignalId}', ca={expected.CommonAddress}, ioa={expected.InformationObjectAddress}, typeId={expected.TypeId}).",
                nameof(value));

        DateTimeOffset source = TruncateToMilliseconds(value.SourceTimestamp);
        return new StationSignalValue(expected, value.Value, value.Quality, source);
    }

    private static void ValidatePoint(PointConfiguration point)
    {
        bool supportedType =
            (point.TypeId == PointCatalog.DigitalTypeId && point.ValueType == ValueType.Digital) ||
            (point.TypeId == PointCatalog.AnalogTypeId && point.ValueType == ValueType.Analog);
        if (!supportedType)
            throw new ArgumentException(
                $"Station point must be TypeId 30/Digital or TypeId 36/Analog: signalId='{point.SignalId}', ca={point.CommonAddress}, ioa={point.InformationObjectAddress}, typeId={point.TypeId}.",
                nameof(point));

        if (point.CommonAddress is < 1 or > 65535)
            throw new ArgumentException(
                $"Station point common address out of range: signalId='{point.SignalId}', ca={point.CommonAddress}, ioa={point.InformationObjectAddress}, typeId={point.TypeId}.",
                nameof(point));

        if (point.InformationObjectAddress is < 0 or > MaxInformationObjectAddress)
            throw new ArgumentException(
                $"Station point information object address out of range: signalId='{point.SignalId}', ca={point.CommonAddress}, ioa={point.InformationObjectAddress}, typeId={point.TypeId}.",
                nameof(point));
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

    private readonly record struct PointKey(int CommonAddress, int InformationObjectAddress);
}
