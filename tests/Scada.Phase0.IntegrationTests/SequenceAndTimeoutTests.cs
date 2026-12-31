using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Scada.Core;
using Scada.Phase0.IntegrationTests.Support;
using Scada.Protocol.Iec104;
using Xunit;

namespace Scada.Phase0.IntegrationTests;

/// <summary>
/// Raw-wire tests for IEC 104 sequence-number/S-frame ownership and real T1 timeout enforcement. These tests use
/// the optional internal sequence trace (never enabled in production) to prove lib60870 acknowledges received
/// I-frames at W or T2 and still closes a connection whose sent I-frame is never confirmed within T1.
/// </summary>
public class SequenceAndTimeoutTests
{
    private static readonly DateTimeOffset SampleTimestamp = new(2026, 12, 26, 12, 0, 0, 250, TimeSpan.Zero);

    private static byte[] Header(byte typeId, byte vsq, int cause, int ca)
        => [typeId, vsq, (byte)(cause & 0x3F), 0, (byte)(ca & 0xFF), (byte)((ca >> 8) & 0xFF)];

    private static byte[] Ioa(int ioa)
        => [(byte)(ioa & 0xFF), (byte)((ioa >> 8) & 0xFF), (byte)((ioa >> 16) & 0xFF)];

    private static byte[] Cp56(DateTimeOffset timestamp)
    {
        DateTime utc = timestamp.ToUniversalTime().UtcDateTime;
        int msec = (utc.Second * 1000) + utc.Millisecond;
        int dow = utc.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)utc.DayOfWeek;
        return
        [
            (byte)(msec & 0xFF),
            (byte)((msec >> 8) & 0xFF),
            (byte)(utc.Minute & 0x3F),
            (byte)(utc.Hour & 0x1F),
            (byte)(((dow & 0x07) << 5) | (utc.Day & 0x1F)),
            (byte)(utc.Month & 0x0F),
            (byte)(utc.Year % 100),
        ];
    }

    private static byte[] Asdu(params byte[][] parts)
    {
        var bytes = new List<byte>();
        foreach (byte[] part in parts)
            bytes.AddRange(part);
        return bytes.ToArray();
    }

    private static byte[] DigitalAsdu(int ioa, bool value, DateTimeOffset ts)
        => Asdu(
            Header(30, 0x01, 20, 1),
            Ioa(ioa),
            [(byte)(value ? 1 : 0)],
            Cp56(ts));

    private static byte[] InterrogationAsdu(int cause)
        => Asdu(Header(100, 0x01, cause, 1), Ioa(0), [20]);

    private static (ClientEndpointConfiguration Endpoint, Iec104ConnectionOptions Options) BuildSingleSignal(
        int port,
        TimeSpan t3KeepAlive,
        TimeSpan giTimeout)
    {
        var signal = new ClientSignalConfiguration(
            "RTU-001.D1001",
            "Breaker",
            ValueType.Digital,
            1,
            1001,
            [PointCatalog.DigitalTypeId],
            true);
        var endpoint = new ClientEndpointConfiguration("RTU-001", "127.0.0.1", port, [signal]);
        var point = new PointConfiguration(
            new SignalId("RTU-001", "RTU-001.D1001"),
            1,
            1001,
            PointCatalog.DigitalTypeId,
            ValueType.Digital);
        var options = new Iec104ConnectionOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Point = point,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            StartDtTimeout = TimeSpan.FromSeconds(2),
            GiTimeout = giTimeout,
            T3KeepAlive = t3KeepAlive,
            MaxRetries = 0,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50),
            RetryMaxDelay = TimeSpan.FromMilliseconds(100),
            MaxQueuedSamples = 100,
        };
        return (endpoint, options);
    }

    [Fact]
    public async Task ReceiveWReceivedIFrames_SendsSFrameWithCorrectNR_ImmediatelyAtW()
    {
        var receivedS = new ConcurrentQueue<Apdu>();
        var serverErrors = new ConcurrentQueue<Exception>();
        var peer = new RawTcpTestServer(async (stream, ct) =>
        {
            try
            {
                int serverSendSequence = 0;
                while (!ct.IsCancellationRequested)
                {
                    Apdu? apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                    if (apdu is null)
                        return;

                    if (apdu.Kind == ApduKind.U)
                    {
                        byte? reply = apdu.Control switch
                        {
                            Iec104Wire.StartDtAct => Iec104Wire.StartDtCon,
                            Iec104Wire.TestFrAct => Iec104Wire.TestFrCon,
                            Iec104Wire.StopDtAct => Iec104Wire.StopDtCon,
                            _ => null,
                        };
                        if (reply is not null)
                            await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(reply.Value), ct).ConfigureAwait(false);
                        continue;
                    }

                    if (apdu.Kind == ApduKind.S)
                    {
                        receivedS.Enqueue(apdu);
                        continue;
                    }

                    if (apdu.Kind != ApduKind.I || apdu.Asdu.Length < 6)
                        continue;

                    int nextExpectedFromClient = (apdu.SendSeq + 1) % 32768;
                    if ((apdu.Asdu[2] & 0x3F) != 6)
                        continue;

                    // Exactly eight I-frames: activation confirm + six data frames + termination. W=8 must trigger
                    // an S-frame immediately, long before T2 (9s with T3=10s).
                    var frames = new List<byte[]>
                    {
                        InterrogationAsdu(7),
                    };
                    for (int i = 0; i < 6; i++)
                        frames.Add(DigitalAsdu(1001, i % 2 == 0, SampleTimestamp.AddMilliseconds(i)));
                    frames.Add(InterrogationAsdu(10));

                    foreach (byte[] asdu in frames)
                    {
                        await Iec104Wire.WriteAsync(
                            stream,
                            Iec104Wire.CreateIFrame(serverSendSequence++ % 32768, nextExpectedFromClient, asdu),
                            ct).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                serverErrors.Enqueue(ex);
            }
        });

        await using (peer)
        {
            (ClientEndpointConfiguration endpoint, Iec104ConnectionOptions options) =
                BuildSingleSignal(peer.Port, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5));
            var trace = new ConcurrentQueue<Iec104SequenceTraceEntry>();
            var log = new RecordingLog();
            var client = new Iec104EndpointClient(endpoint, options, log, null, trace.Enqueue);
            var probe = new ClientProbe(client);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));
                await client.RequestInitialValuesAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));
                await Wait.UntilAsync(
                    () => trace.Any(t => t.Direction == "tx" && t.FrameType == "S" && t.SFrameSent),
                    TimeSpan.FromSeconds(3),
                    "S-frame triggered by W");
                await Wait.UntilAsync(() => !receivedS.IsEmpty, TimeSpan.FromSeconds(3), "peer receives S-frame");

                Iec104SequenceTraceEntry sFrame = Assert.Single(
                    trace.ToArray(),
                    t => t.Direction == "tx" && t.FrameType == "S");
                Assert.True(sFrame.SFrameSent);
                Assert.Equal("W", sFrame.SFrameReason);
                Assert.Equal(8, sFrame.ReceiveSequenceNumber);
                Assert.Equal(8, sFrame.LastConfirmedReceiveSequenceNumber);
                Assert.Equal(0, sFrame.UnconfirmedIFrames);

                Apdu peerS = Assert.Single(receivedS.ToArray());
                Assert.Equal(ApduKind.S, peerS.Kind);
                Assert.Equal(8, peerS.ReceiveSeq);

                Iec104SequenceTraceEntry[] rxI = trace
                    .Where(t => t.Direction == "rx" && t.FrameType == "I")
                    .OrderBy(t => t.Timestamp)
                    .ToArray();
                Assert.Equal(8, rxI.Length);
                Assert.Equal(Enumerable.Range(0, 8), rxI.Select(t => t.ReceiveSequenceNumber));
                Assert.Equal(Enumerable.Range(1, 8), rxI.Select(t => t.UnconfirmedIFrames));

                await Wait.UntilAsync(() => probe.Samples.Length >= 6, TimeSpan.FromSeconds(3), "six GI samples decoded");
                Assert.False(log.HasEvent("decode_failed"));
                Assert.Empty(serverErrors);
                await client.DisconnectAsync(cts.Token);
            }
            finally
            {
                await client.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task UnconfirmedSentIFrame_RealT1Timeout_ClosesConnection_BeforeGiTimeout()
    {
        var giSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var eofSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverErrors = new ConcurrentQueue<Exception>();
        var peer = new RawTcpTestServer(async (stream, ct) =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    Apdu? apdu = await Iec104Wire.ReadApduAsync(stream, ct).ConfigureAwait(false);
                    if (apdu is null)
                    {
                        eofSeen.TrySetResult();
                        return;
                    }

                    if (apdu.Kind == ApduKind.U)
                    {
                        byte? reply = apdu.Control switch
                        {
                            Iec104Wire.StartDtAct => Iec104Wire.StartDtCon,
                            Iec104Wire.TestFrAct => Iec104Wire.TestFrCon,
                            Iec104Wire.StopDtAct => Iec104Wire.StopDtCon,
                            _ => null,
                        };
                        if (reply is not null)
                            await Iec104Wire.WriteAsync(stream, Iec104Wire.CreateUFrame(reply.Value), ct).ConfigureAwait(false);
                        continue;
                    }

                    if (apdu.Kind == ApduKind.I && apdu.Asdu.Length >= 6 &&
                        apdu.Asdu[0] == 100 && (apdu.Asdu[2] & 0x3F) == 6)
                    {
                        giSeen.TrySetResult();
                    }

                    // Deliberately never send any I/S frame carrying N(R)=1, so the client's GI I-frame stays
                    // unconfirmed and must trip the client's real T1 (2s with T3KeepAlive=1s).
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                serverErrors.Enqueue(ex);
            }
        });

        await using (peer)
        {
            (ClientEndpointConfiguration endpoint, Iec104ConnectionOptions options) =
                BuildSingleSignal(peer.Port, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
            var log = new RecordingLog();
            var client = new Iec104EndpointClient(endpoint, options, log);
            var probe = new ClientProbe(client);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await client.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));

                var sw = Stopwatch.StartNew();
                Task giTask = client.RequestInitialValuesAsync(cts.Token);
                await giSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));
                long giSentElapsedMs = sw.ElapsedMilliseconds;

                Exception? failure = await Record.ExceptionAsync(async () => await giTask.WaitAsync(TimeSpan.FromSeconds(8)));
                sw.Stop();

                Assert.NotNull(failure);
                Assert.IsAssignableFrom<IOException>(failure);
                Assert.IsNotType<TimeoutException>(failure);
                long sinceGiMs = sw.ElapsedMilliseconds - giSentElapsedMs;
                Assert.InRange(sinceGiMs, 1500, 6000);

                await eofSeen.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Equal(CommunicationState.Disconnected, client.State);
                Assert.Contains(probe.States, s => s == CommunicationState.Disconnected);
                Assert.Contains(log.Entries, e => e.EventName == "interrogation_sent");
                Assert.Empty(serverErrors);
            }
            finally
            {
                await client.DisposeAsync();
            }
        }
    }
}
