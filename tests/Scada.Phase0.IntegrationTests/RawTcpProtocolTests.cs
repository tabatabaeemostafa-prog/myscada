using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Scada.Core;
using Scada.Phase0.IntegrationTests.Support;
using Scada.Protocol.Iec104;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// Raw-socket protocol tests. A hand-written loopback peer stands in for the remote side so the bytes on the wire
/// can be asserted directly:
///  - a fake outstation that checks the client only ever sends the general-interrogation ASDU (no commands),
///  - a malformed/garbage server and a silent (STARTDT never confirmed) server for bounded-failure behaviour,
///  - a raw client that writes a C_SC_NA_1 command to the in-process <see cref="Iec104SignalServer"/> and must be rejected.
/// </summary>
public class RawTcpProtocolTests
{
    // Command / control TypeIDs from IEC 60870-5-101/104 that a read-only master must never emit.
    // 45..51: C_SC/C_DC/C_RC/C_SE (single, double, regulating step, setpoint)
    // 58..64: C_BO/C_TS (bitstring, test command)
    // 100 is allowed only as C_IC_NA_1 (interrogation). 101..107 are other command/counter/test types.
    private static readonly int[] ForbiddenTypeIds =
        [45, 46, 47, 48, 49, 50, 51, 58, 59, 60, 61, 62, 63, 64, 101, 102, 103, 104, 105, 106, 107];

    private static readonly byte StartDtAct = Iec104Wire.StartDtAct;
    private static readonly byte StartDtCon = Iec104Wire.StartDtCon;
    private static readonly byte StopDtAct = Iec104Wire.StopDtAct;
    private static readonly byte StopDtCon = Iec104Wire.StopDtCon;
    private static readonly byte TestFrAct = Iec104Wire.TestFrAct;
    private static readonly byte TestFrCon = Iec104Wire.TestFrCon;

    private static bool IsForbiddenTypeId(int typeId) => Array.IndexOf(ForbiddenTypeIds, typeId) >= 0;

    // ---------- raw ASDU builders (wire bytes, independent of the production mapper) ----------

    /// <summary>C_IC_NA_1 station interrogation (TypeID 100, one object at IOA 0 with QOI=20).</summary>
    private static byte[] InterrogationAsdu(byte cot, bool negative = false, byte ca = 1)
        => [100, 0x01, (byte)(cot | (negative ? 0x40 : 0x00)), 0x00, ca, 0x00, 0x00, 0x00, 0x00, 0x14];

    /// <summary>M_SP_TB_1 (TypeID 30): single point with CP56Time2a, one object.</summary>
    private static byte[] DigitalSampleAsdu(bool value, byte qualityBits, DateTimeOffset timestamp, int ioa = 1001, byte cot = 20)
    {
        byte[] cp56 = EncodeCp56(timestamp);
        return
        [
            30, 0x01, cot, 0x00, 0x01, 0x00,
            (byte)(ioa & 0xFF), (byte)((ioa >> 8) & 0x7F), (byte)((ioa >> 16) & 0xFF),
            (byte)((value ? 0x01 : 0x00) | (qualityBits & 0xF0)),
            cp56[0], cp56[1], cp56[2], cp56[3], cp56[4], cp56[5], cp56[6],
        ];
    }

    /// <summary>CP56Time2a: [ms lo][ms hi][min|IV][hour|SU][day|DOW][month][year], ms of minute little-endian.</summary>
    private static byte[] EncodeCp56(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        int millisecondOfMinute = (utc.Second * 1000) + utc.Millisecond;
        int dayOfWeek = utc.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)utc.DayOfWeek; // IEC: 1=Monday .. 7=Sunday
        return
        [
            (byte)(millisecondOfMinute & 0xFF),
            (byte)((millisecondOfMinute >> 8) & 0xFF),
            (byte)(utc.Minute & 0x3F),
            (byte)(utc.Hour & 0x1F),
            (byte)(((dayOfWeek & 0x07) << 5) | (utc.Day & 0x1F)),
            (byte)(utc.Month & 0x0F),
            (byte)(utc.Year % 100),
        ];
    }

    private static Iec104ConnectionOptions ClientOptions(
        int port,
        int connectTimeoutMs = 500,
        int startDtTimeoutMs = 400,
        int giTimeoutMs = 500,
        int maxRetries = 2,
        int baseDelayMs = 50,
        int maxDelayMs = 100)
        => new()
        {
            Host = "127.0.0.1",
            Port = port,
            Point = PointCatalog.Digital,
            ConnectTimeout = TimeSpan.FromMilliseconds(connectTimeoutMs),
            StartDtTimeout = TimeSpan.FromMilliseconds(startDtTimeoutMs),
            GiTimeout = TimeSpan.FromMilliseconds(giTimeoutMs),
            T3KeepAlive = TimeSpan.FromSeconds(2),
            MaxRetries = maxRetries,
            RetryBaseDelay = TimeSpan.FromMilliseconds(baseDelayMs),
            RetryMaxDelay = TimeSpan.FromMilliseconds(maxDelayMs),
            MaxQueuedSamples = 10,
        };

    private readonly record struct ObservedInbound(int TypeId, int Cot, int SendSeq);

    // ---------- fake outstation ----------

    [Fact]
    public async Task ClientAdapter_AgainstFakeOutstation_SendsOnlyGeneralInterrogation_AndDecodesGiSample()
    {
        const byte ca = 1;
        const int ioa = 1001;
        var sampleTs = new DateTimeOffset(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);
        var inbound = new ConcurrentQueue<ObservedInbound>();

        await using var fake = new RawTcpTestServer(async (stream, ct) =>
        {
            int serverSendSeq = 0;
            int nextExpectedFromClient = 0;

            while (!ct.IsCancellationRequested)
            {
                var apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                if (apdu is null)
                    return;

                if (apdu.Kind == ApduKind.U)
                {
                    byte? reply = apdu.Control switch
                    {
                        // StartDtAct / StopDtAct / TestFrAct are the only U-frames a master may send.
                        _ when apdu.Control == StartDtAct => StartDtCon,
                        _ when apdu.Control == TestFrAct => TestFrCon,
                        _ when apdu.Control == StopDtAct => StopDtCon,
                        _ => null,
                    };
                    if (reply is not null)
                        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(reply.Value), ct).ConfigureAwait(false);
                    continue;
                }

                if (apdu.Kind != ApduKind.I)
                    continue; // S-frames need no answer for the short exchanges in this test

                if (apdu.Asdu.Length < 6)
                    continue;

                int typeId = apdu.Asdu[0];
                int cot = apdu.Asdu[2] & 0x3F;
                inbound.Enqueue(new ObservedInbound(typeId, cot, apdu.SendSeq));
                nextExpectedFromClient = (apdu.SendSeq + 1) % 32768;

                if (typeId == 100 && cot == 6)
                {
                    // Interrogation: ACT_CON, then the single digital point, then ACT_TERM.
                    var actCon = Iec104Wire.CreateIFrame(serverSendSeq++ % 32768, nextExpectedFromClient, InterrogationAsdu(7, ca: ca));
                    var sample = Iec104Wire.CreateIFrame(serverSendSeq++ % 32768, nextExpectedFromClient, DigitalSampleAsdu(true, 0x00, sampleTs, ioa, cot: 20));
                    var actTerm = Iec104Wire.CreateIFrame(serverSendSeq++ % 32768, nextExpectedFromClient, InterrogationAsdu(10, ca: ca));
                    await Iec104Wire.WriteAsync(stream, actCon, ct).ConfigureAwait(false);
                    await Iec104Wire.WriteAsync(stream, sample, ct).ConfigureAwait(false);
                    await Iec104Wire.WriteAsync(stream, actTerm, ct).ConfigureAwait(false);
                }
            }
        });

        var log = new RecordingLog();
        var options = ClientOptions(fake.Port);
        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var probe = new ClientProbe(client);

            await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var sample = await probe.WaitForSampleAsync(_ => true, TimeSpan.FromSeconds(10));
            Assert.Equal(PointCatalog.Digital.SignalId, sample.SignalId);
            Assert.Equal(ValueType.Digital, sample.Value.Type);
            Assert.True(sample.Value.Digital);
            Assert.Equal(SignalQuality.Good, sample.Quality);
            Assert.Equal(sampleTs, sample.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, sample.CommunicationState);
            Assert.Equal(SignalChangeReason.Initial, sample.ChangeReason);

            await client.DisconnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(8));
            await Wait.UntilAsync(() => !inbound.IsEmpty, TimeSpan.FromSeconds(3), "fake outstation never received an I-frame");

            var observed = inbound.ToArray();

            // The master is read-only: the ONLY I-frame ASDU it may emit is the station general interrogation.
            Assert.NotEmpty(observed);
            Assert.All(observed, f => Assert.Equal(100, f.TypeId));
            Assert.All(observed, f => Assert.Equal(6, f.Cot)); // ACTIVATION, never a command or direct-execute
            Assert.DoesNotContain(observed, f => IsForbiddenTypeId(f.TypeId));
            Assert.Equal(1, observed.Count(f => f.TypeId == 100)); // exactly one GI for one RequestInitialValuesAsync

            Assert.Empty(fake.HandlerErrors);
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    // ---------- malformed / silent server ----------

    [Fact]
    public async Task Runner_AgainstGarbageServer_ExhaustsBoundedRetries_AndReturnsFailedWithoutThrowing()
    {
        int connectionNumber = 0;
        await using var fake = new RawTcpTestServer(async (stream, ct) =>
        {
            int n = Interlocked.Increment(ref connectionNumber);
            byte[] garbage = (n % 2) == 1
                // Invalid start bytes, an APDU with an impossible length and a bogus control field.
                ? [0x00, 0xFF, 0x68, 0x02, 0x11, 0x22, 0x68, 0xFF, 0x01, 0x02, 0x03, 0x04]
                // Truncated APDU: declares 0x20 bytes of body but the server closes after 3.
                : [0x68, 0x20, 0x00, 0x01, 0x02];

            await Iec104Wire.WriteAsync(stream, garbage, ct).ConfigureAwait(false);
            // Returning from the handler closes the connection (EOF/RST) right after the garbage.
        });

        var log = new RecordingLog();
        var options = ClientOptions(fake.Port, connectTimeoutMs: 500, startDtTimeoutMs: 300, giTimeoutMs: 300, maxRetries: 2);

        var runner = new AcquisitionRunner(() => new Iec104ClientAdapter(options, log), options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var sw = Stopwatch.StartNew();
        var result = await runner.RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(20));
        sw.Stop();

        Assert.Equal(AcquisitionResult.Failed, result);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"garbage-server retry exhaustion took {sw.Elapsed.TotalSeconds:F1}s (must stay bounded)");

        // 1 initial attempt + MaxRetries reconnects, all accepted by the fake server.
        Assert.True(fake.Accepted >= 1 + options.MaxRetries, $"expected at least {1 + options.MaxRetries} connection attempts, fake server accepted {fake.Accepted}");
        Assert.Empty(probe.Samples);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Connected);
        Assert.Equal(CommunicationState.Failed, probe.States.Last().State);
        Assert.All(probe.States, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason), "every RunnerStateChange must have a populated reason"));
        Assert.True(log.Entries.Count > 0, "malformed data / failed attempts must be logged");
        Assert.False(cts.IsCancellationRequested, "the runner must finish from retry exhaustion, not from the test's safety timeout");
        Assert.Empty(fake.HandlerErrors);
    }

    [Fact]
    public async Task ClientAdapter_WhenStartDtIsNeverConfirmed_FailsWithinStartDtTimeout()
    {
        int startDtActSeen = 0;
        await using var silent = new RawTcpTestServer(async (stream, ct) =>
        {
            byte[] startDtFrame = Iec104Wire.CreateUFrame(StartDtAct);
            var buffer = new byte[256];
            while (!ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                    return; // client closed

                for (int i = 0; i + startDtFrame.Length <= read; i++)
                {
                    if (buffer.AsSpan(i, startDtFrame.Length).SequenceEqual(startDtFrame))
                    {
                        Interlocked.Increment(ref startDtActSeen);
                        break;
                    }
                }

                // Deliberately never answer STARTDT_ACT.
            }
        });

        var log = new RecordingLog();
        var options = ClientOptions(silent.Port, connectTimeoutMs: 1000, startDtTimeoutMs: 400);

        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var probe = new ClientProbe(client);
            var sw = Stopwatch.StartNew();
            var ex = await Record.ExceptionAsync(() => client.ConnectAsync(cts.Token));
            sw.Stop();

            Assert.False(cts.IsCancellationRequested, "ConnectAsync must fail from StartDtTimeout, not from the test's safety token");
            Assert.NotNull(ex);
            Assert.DoesNotContain(probe.States, s => s == CommunicationState.Connected);
            Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(150), $"StartDt timeout fired suspiciously early after {sw.ElapsedMilliseconds}ms (configured 400ms)");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"StartDt timeout took {sw.Elapsed.TotalSeconds:F1}s; expected a bounded failure near 400ms");
            Assert.True(silent.Accepted >= 1, "the fake server never accepted the TCP connection");
            await Wait.UntilAsync(
                () => Volatile.Read(ref startDtActSeen) >= 1,
                TimeSpan.FromSeconds(2),
                "the adapter never sent STARTDT_ACT before its StartDtTimeout expired");
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    // ---------- raw client attempting a command against the in-process server ----------

    [Fact]
    public async Task Server_RejectsInboundCScNa1Command_WithoutChangingValueOrConfirming()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();
        var initialTs = new DateTimeOffset(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.SetSignal(SignalValue.FromDigital(true), SignalQuality.Good, initialTs);
        server.Start("127.0.0.1", port);
        Assert.True(server.IsRunning);

        using var tcp = new TcpClient { NoDelay = true };
        using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, connectCts.Token);
        }

        Stream stream = tcp.GetStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        // STARTDT handshake so the server accepts I-frames.
        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(StartDtAct), cts.Token);
        Apdu? startDtCon = await Iec104Wire.ReadApduAsync(stream, cts.Token);
        Assert.NotNull(startDtCon);
        Assert.Equal(ApduKind.U, startDtCon!.Kind);
        Assert.Equal(StartDtCon, startDtCon.Control);

        // C_SC_NA_1 (TypeID 45), single object, COT=6 (ACTIVATION), CA=1, IOA=1001, SCO=1 (close/ON).
        byte[] commandAsdu = [45, 0x01, 0x06, 0x00, 0x01, 0x00, 0xE9, 0x03, 0x00, 0x01];
        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateIFrame(0, 0, commandAsdu), cts.Token);

        // The server must record the inbound TypeID, log the rejection, and leave state untouched.
        await Wait.UntilAsync(
            () => server.ReceivedInboundTypeIds.Contains(45),
            TimeSpan.FromSeconds(5),
            $"server did not record the inbound TypeID 45 (recorded: [{string.Join(",", server.ReceivedInboundTypeIds)}])");
        await Wait.UntilAsync(
            () => log.HasEvent("inbound_asdu_rejected"),
            TimeSpan.FromSeconds(5),
            $"server did not log 'inbound_asdu_rejected'. Log events: {log.EventSummary()}");

        Assert.True(server.Current.Value.Digital, "a rejected command must not change the current value");
        Assert.Equal(SignalQuality.Good, server.Current.Quality);
        Assert.Equal(initialTs, server.Current.SourceTimestamp);
        Assert.Equal(0, server.InterrogationCount);

        // Listen for a bounded window: no positive command confirmation (TypeID 45) and no positive
        // interrogation confirmation (TypeID 100, COT 7, negative bit clear) may be emitted.
        var received = new List<Apdu>();
        using (var window = new CancellationTokenSource(TimeSpan.FromMilliseconds(600)))
        {
            try
            {
                while (true)
                {
                    var apdu = await Iec104Wire.ReadApduAsync(stream, window.Token);
                    if (apdu is null)
                        break;
                    received.Add(apdu);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        var outboundIFrames = received.Where(a => a.Kind == ApduKind.I).ToArray();
        Assert.DoesNotContain(outboundIFrames, a => a.Asdu.Length > 0 && IsForbiddenTypeId(a.Asdu[0]));
        Assert.DoesNotContain(outboundIFrames, a => a.Asdu.Length >= 3 && a.Asdu[0] == 45);
        Assert.DoesNotContain(
            outboundIFrames,
            a => a.Asdu.Length >= 3 && a.Asdu[0] == 100 && (a.Asdu[2] & 0x3F) == 7 && (a.Asdu[2] & 0x40) == 0);

        // Server-side sanity: the inbound list must only contain the rejected command.
        Assert.DoesNotContain(100, server.ReceivedInboundTypeIds);
        Assert.True(server.Current.Value.Digital, "value must still be unchanged after the observation window");

        tcp.Close();
        await Wait.UntilAsync(
            () => server.OpenConnections == 0,
            TimeSpan.FromSeconds(5),
            $"server still reports OpenConnections={server.OpenConnections} after the raw client closed its socket");
    }

    [Fact]
    public async Task Server_RejectsResetProcessRoutedToInterrogationHandler_AndRejectsGiDeactivation()
    {
        var log = new RecordingLog();
        int port = Wait.GetFreePort();

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.Start("127.0.0.1", port);

        using var tcp = new TcpClient { NoDelay = true };
        using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, connectCts.Token);
        }

        Stream stream = tcp.GetStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(StartDtAct), cts.Token);
        Apdu? startDtCon = await Iec104Wire.ReadApduAsync(stream, cts.Token);
        Assert.NotNull(startDtCon);
        Assert.Equal(StartDtCon, startDtCon!.Control);

        // C_RP_NA_1 (TypeID 105), COT=ACTIVATION, CA=1, IOA=0, QRP=20: a reset-process command crafted to look like
        // QOI=20. Because no reset-process handler is registered, lib60870 hands it to the default ASDU handler, which
        // must record and reject it without confirmation, echo or state change.
        byte[] resetProcessWithQrp20 = [105, 0x01, 0x06, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x14];
        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateIFrame(0, 0, resetProcessWithQrp20), cts.Token);

        // C_IC_NA_1 (TypeID 100) DEACTIVATION (COT 8) reaches the interrogation callback (lib60870 routes both
        // ACTIVATION and DEACTIVATION there) and must be rejected as well.
        byte[] deactivation = InterrogationAsdu(cot: 8);
        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateIFrame(1, 0, deactivation), cts.Token);

        // No I-frame answer may be emitted for the two rejected frames.
        var quietFrames = new List<Apdu>();
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(400)))
        {
            try
            {
                while (true)
                {
                    var apdu = await Iec104Wire.ReadApduAsync(stream, quiet.Token);
                    if (apdu is null)
                        break;
                    quietFrames.Add(apdu);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        Assert.DoesNotContain(quietFrames, a => a.Kind == ApduKind.I);
        Assert.Equal(0, server.InterrogationCount);
        await Wait.UntilAsync(
            () => server.ReceivedInboundTypeIds.Contains(105) && log.HasEvent("interrogation_rejected"),
            TimeSpan.FromSeconds(5),
            $"expected TypeID 105 to be recorded and the deactivation rejected. Recorded: [{string.Join(",", server.ReceivedInboundTypeIds)}], log: {log.EventSummary()}");
        Assert.Equal(105, Assert.Single(server.ReceivedInboundTypeIds));
        var rejectedDeactivation = Assert.Single(log.Entries, e => e.EventName == "interrogation_rejected");
        Assert.Equal(100, Convert.ToInt32(rejectedDeactivation.Fields["type_id"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("DEACTIVATION", rejectedDeactivation.Fields["cot"]?.ToString());

        // A valid station interrogation on the same connection is still answered exactly once (ACT_CON, sample, ACT_TERM).
        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateIFrame(2, 0, InterrogationAsdu(cot: 6)), cts.Token);
        var giFrames = new List<Apdu>();
        using (var window = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            try
            {
                while (giFrames.Count(a => a.Kind == ApduKind.I) < 3)
                {
                    var apdu = await Iec104Wire.ReadApduAsync(stream, window.Token);
                    if (apdu is null)
                        break;
                    giFrames.Add(apdu);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        var giIFrames = giFrames.Where(a => a.Kind == ApduKind.I).ToArray();
        Assert.Equal(3, giIFrames.Length);
        Assert.Equal(100, giIFrames[0].Asdu[0]);
        Assert.Equal(7, giIFrames[0].Asdu[2] & 0x3F);
        Assert.Equal(30, giIFrames[1].Asdu[0]);
        Assert.Equal(20, giIFrames[1].Asdu[2] & 0x3F);
        Assert.Equal(100, giIFrames[2].Asdu[0]);
        Assert.Equal(10, giIFrames[2].Asdu[2] & 0x3F);
        Assert.Equal(1, server.InterrogationCount);

        tcp.Close();
        await Wait.UntilAsync(
            () => server.OpenConnections == 0,
            TimeSpan.FromSeconds(5),
            $"server still reports OpenConnections={server.OpenConnections} after the raw client closed its socket");
    }

    [Fact]
    public async Task ClientAdapter_NegativeGiTermination_FailsRequest_WithoutDeliveringSamples()
    {
        await using var fake = new RawTcpTestServer(async (stream, ct) =>
        {
            while (!ct.IsCancellationRequested)
            {
                var apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                if (apdu is null)
                    return;

                if (apdu.Kind == ApduKind.U)
                {
                    if (apdu.Control == StartDtAct)
                        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(StartDtCon), ct).ConfigureAwait(false);
                    continue;
                }

                if (apdu.Kind != ApduKind.I || apdu.Asdu.Length < 6)
                    continue;

                int nextExpectedFromClient = (apdu.SendSeq + 1) % 32768;
                if (apdu.Asdu[0] == 100 && (apdu.Asdu[2] & 0x3F) == 6)
                {
                    var actCon = Iec104Wire.CreateIFrame(0, nextExpectedFromClient, InterrogationAsdu(7));
                    var negativeTerm = Iec104Wire.CreateIFrame(1, nextExpectedFromClient, InterrogationAsdu(10, negative: true));
                    await Iec104Wire.WriteAsync(stream, actCon, ct).ConfigureAwait(false);
                    await Iec104Wire.WriteAsync(stream, negativeTerm, ct).ConfigureAwait(false);
                }
            }
        });

        var log = new RecordingLog();
        var options = ClientOptions(fake.Port);
        var client = new Iec104ClientAdapter(options, log);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var probe = new ClientProbe(client);
            await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

            var ex = await Record.ExceptionAsync(
                () => client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.IsType<InvalidOperationException>(ex);
            Assert.True(
                log.HasEvent("gi_negative_termination"),
                $"expected gi_negative_termination log entry. Log events: {log.EventSummary()}");
            Assert.True(log.HasEvent("gi_confirmed"), $"expected gi_confirmed before the negative termination. Log events: {log.EventSummary()}");
            Assert.Empty(probe.Samples);

            await client.DisconnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Empty(fake.HandlerErrors);
        }
        finally
        {
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Runner_ConnectRefused_ReportsConnectionFailed_NotTimeout()
    {
        int closedPort = Wait.GetFreePort(); // reserve and release: nothing listens on this port
        var log = new RecordingLog();
        // Connect timeout is deliberately longer than the OS refusal latency (Windows loopback takes up to ~2s to
        // report WSAECONNREFUSED), so the failure is a real socket refusal rather than our own timeout firing first.
        var options = ClientOptions(
            closedPort,
            connectTimeoutMs: 6000,
            startDtTimeoutMs: 400,
            giTimeoutMs: 500,
            maxRetries: 1,
            baseDelayMs: 50,
            maxDelayMs: 100);
        var runner = new AcquisitionRunner(() => new Iec104ClientAdapter(options, log), options, log);
        var probe = new RunnerProbe(runner);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var result = await runner.RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(AcquisitionResult.Failed, result);
        Assert.DoesNotContain(probe.States, s => s.State == CommunicationState.Connected);
        var reconnect = Assert.Single(probe.States, s => s.State == CommunicationState.Reconnecting);
        Assert.Equal(1, reconnect.Attempt);
        Assert.Equal("connection_failed", reconnect.Reason);

        var failures = log.Entries.Where(e => e.EventName == "attempt_failed").ToArray();
        Assert.Equal(2, failures.Length); // 1 initial attempt + MaxRetries(1)
        Assert.All(failures, f => Assert.Equal("connection_failed", f.Fields["reason"]?.ToString()));
    }

    [Fact]
    public void Server_SetSignal_RejectsAnalogValuesOutsideShortFloatRange()
    {
        var log = new RecordingLog();
        using var server = new Iec104SignalServer(PointCatalog.Analog, log);
        var ts = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        SignalSnapshot before = server.Current;

        Assert.ThrowsAny<ArgumentException>(() => server.SetSignal(SignalValue.FromAnalog(1e39), SignalQuality.Good, ts));
        Assert.ThrowsAny<ArgumentException>(() => server.SetSignal(SignalValue.FromAnalog(double.PositiveInfinity), SignalQuality.Good, ts));
        Assert.ThrowsAny<ArgumentException>(() => server.SetSignal(SignalValue.FromAnalog(double.NaN), SignalQuality.Good, ts));

        Assert.Equal(0d, server.Current.Value.Analog);
        Assert.Equal(before, server.Current); // rejected updates must not alter value, quality or timestamp
    }

    [Fact]
    public async Task Server_BoundsInboundTypeHistoryAndRejectionLogs_UnderFlood()
    {
        const int floodFrames = 120;
        var log = new RecordingLog();
        int port = Wait.GetFreePort();

        using var server = new Iec104SignalServer(PointCatalog.Digital, log);
        server.Start("127.0.0.1", port);

        using var tcp = new TcpClient { NoDelay = true };
        using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, connectCts.Token);
        }

        Stream stream = tcp.GetStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(StartDtAct), cts.Token);
        Apdu? startDtCon = await Iec104Wire.ReadApduAsync(stream, cts.Token);
        Assert.NotNull(startDtCon);
        Assert.Equal(StartDtCon, startDtCon!.Control);

        // Flood the outstation with C_SC_NA_1 command frames (TypeID 45). Every one must be rejected; the recorded
        // TypeID history must stay capped and the rejection log must be throttled.
        byte[] commandAsdu = [45, 0x01, 0x06, 0x00, 0x01, 0x00, 0xE9, 0x03, 0x00, 0x01];
        using (var sendCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            for (int seq = 0; seq < floodFrames; seq++)
            {
                await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateIFrame(seq % 32768, 0, commandAsdu), sendCts.Token);
                if ((seq + 1) % 8 == 0)
                    await Task.Delay(25, sendCts.Token); // stay well below the library's per-connection receive queue
            }
        }

        // At least 100 rejections must have been processed (the 100th is logged as a throttled summary entry).
        static bool Reached100(RecordingLog recording) => recording.Entries.Any(e =>
            e.EventName == "inbound_asdu_rejected" &&
            e.Fields.TryGetValue("rejected_total", out object? total) &&
            Convert.ToInt64(total, System.Globalization.CultureInfo.InvariantCulture) >= 100);

        await Wait.UntilAsync(
            () => Reached100(log),
            TimeSpan.FromSeconds(10),
            $"flood was not processed far enough: recorded={server.ReceivedInboundTypeIds.Count}, rejectLogs={log.Entries.Count(e => e.EventName == "inbound_asdu_rejected")}");

        // Allow any in-flight rejection handling to finish, then verify both bounds.
        await Task.Delay(250);
        Assert.Equal(64, server.ReceivedInboundTypeIds.Count);
        Assert.All(server.ReceivedInboundTypeIds, typeId => Assert.Equal(45, typeId));
        int rejectionLogs = log.Entries.Count(e => e.EventName == "inbound_asdu_rejected");
        Assert.InRange(rejectionLogs, 21, 30); // first 20 + every 100th: far fewer log lines than rejected frames
        Assert.Equal(0, server.InterrogationCount);
        Assert.True(server.Current.Value.Digital == false, "rejected commands must never change signal state");

        // Nothing was sent back: the only I-frame-capable response would be a command echo, which must not exist.
        var outbound = new List<Apdu>();
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            try
            {
                while (true)
                {
                    var apdu = await Iec104Wire.ReadApduAsync(stream, quiet.Token);
                    if (apdu is null)
                        break;
                    outbound.Add(apdu);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        Assert.DoesNotContain(outbound, a => a.Kind == ApduKind.I);
    }
}
