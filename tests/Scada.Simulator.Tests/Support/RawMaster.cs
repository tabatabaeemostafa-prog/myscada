using System.Collections.Concurrent;
using lib60870;
using lib60870.CS101;
using lib60870.CS104;

namespace Scada.Simulator.Tests.Support;

/// <summary>
/// Thin raw lib60870 master used to observe what the simulator station actually puts on the wire
/// (all ASDUs, including multi-object GI responses and rejected inbound frames).
/// </summary>
internal sealed class RawMaster : IDisposable
{
    private readonly Connection _connection;
    private readonly ConcurrentQueue<ASDU> _asdus = new();
    private readonly ManualResetEventSlim _started = new(false);
    private readonly ApplicationLayerParameters _alParams = new();

    public RawMaster(int port)
    {
        var apci = new APCIParameters
        {
            T0 = 10,
            T1 = 10,
            T2 = 5,
            T3 = 10,
        };

        _connection = new Connection("127.0.0.1", port, apci, _alParams)
        {
            Autostart = false,
            ConnectTimeout = 3000,
            ReceiveTimeout = 1000,
        };

        _connection.SetConnectionHandler(
            (_, connectionEvent) =>
            {
                if (connectionEvent == ConnectionEvent.STARTDT_CON_RECEIVED)
                    _started.Set();
            },
            null);
        _connection.SetASDUReceivedHandler(
            (_, asdu) =>
            {
                _asdus.Enqueue(asdu);
                return true;
            },
            null);
    }

    public void Connect()
    {
        _connection.Connect();
        _connection.SendStartDT();
        if (!_started.Wait(TimeSpan.FromSeconds(5)))
            throw new TimeoutException("No STARTDT_CON was received from the simulator.");
    }

    public void SendInterrogation(int commonAddress = 1, byte qoi = 20)
        => _connection.SendInterrogationCommand(CauseOfTransmission.ACTIVATION, commonAddress, qoi);

    public void SendAsdu(ASDU asdu) => _connection.SendASDU(asdu);

    public ASDU CreateAsdu(CauseOfTransmission cot, int commonAddress)
        => new(_alParams, cot, isTest: false, isNegative: false, oa: 0, commonAddress, isSequence: false);

    public IReadOnlyList<ASDU> ReceivedAsdus() => _asdus.ToArray();

    public void Dispose()
    {
        try
        {
            _connection.Close();
        }
        catch (Exception)
        {
            // Best-effort test cleanup.
        }
    }
}
