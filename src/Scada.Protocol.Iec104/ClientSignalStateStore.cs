using Scada.Core;

namespace Scada.Protocol.Iec104;

/// <summary>Snapshot of one received client signal in either the operational or test state store.</summary>
public sealed record ClientSignalSnapshot(
    ClientSignalConfiguration Signal,
    SignalValue Value,
    SignalQuality Quality,
    DateTimeOffset SourceTimestamp,
    DateTimeOffset ReceiveTimestamp,
    SignalChangeReason ChangeReason,
    bool IsTest);

/// <summary>
/// Keeps operational state and test-flagged state strictly separate: test ASDUs update only the test store and
/// never alter the operational state exposed to subscribers.
/// </summary>
public sealed class ClientSignalStateStore
{
    private readonly object _gate = new();
    private readonly Dictionary<ClientSignalAddressKey, ClientSignalSnapshot> _operational = new();
    private readonly Dictionary<ClientSignalAddressKey, ClientSignalSnapshot> _test = new();

    public void RecordOperational(string endpointId, DecodedClientUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var key = Key(endpointId, update.Signal);
        var snapshot = new ClientSignalSnapshot(
            update.Signal,
            update.Sample.Value,
            update.Sample.Quality,
            update.Sample.SourceTimestamp,
            update.Sample.ReceiveTimestamp,
            update.Sample.ChangeReason,
            IsTest: false);
        lock (_gate)
            _operational[key] = snapshot;
    }

    public void RecordTest(string endpointId, DecodedClientUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var key = Key(endpointId, update.Signal);
        var snapshot = new ClientSignalSnapshot(
            update.Signal,
            update.Sample.Value,
            update.Sample.Quality,
            update.Sample.SourceTimestamp,
            update.Sample.ReceiveTimestamp,
            update.Sample.ChangeReason,
            IsTest: true);
        lock (_gate)
            _test[key] = snapshot;
    }

    public IReadOnlyDictionary<ClientSignalAddressKey, ClientSignalSnapshot> OperationalSnapshot()
    {
        lock (_gate)
            return new Dictionary<ClientSignalAddressKey, ClientSignalSnapshot>(_operational);
    }

    public IReadOnlyDictionary<ClientSignalAddressKey, ClientSignalSnapshot> TestSnapshot()
    {
        lock (_gate)
            return new Dictionary<ClientSignalAddressKey, ClientSignalSnapshot>(_test);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _operational.Clear();
            _test.Clear();
        }
    }

    private static ClientSignalAddressKey Key(string endpointId, ClientSignalConfiguration signal)
        => new(endpointId, signal.CommonAddress, signal.InformationObjectAddress);
}
