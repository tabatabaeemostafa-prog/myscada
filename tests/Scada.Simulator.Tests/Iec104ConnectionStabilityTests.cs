using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Scada.Core;
using Scada.Protocol.Iec104;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;
using Scada.Simulator.Tests.Support;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Tests;

/// <summary>
/// Regression/stability tests for the IEC 60870-5-104 raw-callback/sequence-number defect: the connection must
/// survive beyond the server's default T1 (15s), S-frames must acknowledge received I-frames via lib60870,
/// genuine disconnects must reconnect once with one GI per connection, and the optional sequence trace must be
/// consistent (it is disabled unless a test/debug sink is explicitly supplied).
/// </summary>
public class Iec104ConnectionStabilityTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(15);

    private sealed class SimEnv : IAsyncDisposable
    {
        public SimEnv(string prefix, int port, SimulatorConfig config)
        {
            Temp = new TempDir(prefix);
            ConfigPath = Temp.Combine("config", "simulator.config.json");
            StatePath = Temp.Combine("state", "simulator.state.json");
            Port = port;
            new SimulatorConfigStore().SaveAsync(ConfigPath, config).GetAwaiter().GetResult();
            Service = new SimulatorApplicationService(new SimulatorServiceOptions
            {
                ConfigPath = ConfigPath,
                StatePath = StatePath,
                AutoSaveDelay = TimeSpan.FromSeconds(30),
            }, Log);
        }

        public TempDir Temp { get; }

        public string ConfigPath { get; }

        public string StatePath { get; }

        public int Port { get; }

        public RecordingLog Log { get; } = new();

        public SimulatorApplicationService Service { get; }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Service.DisposeAsync();
            }
            finally
            {
                Temp.Dispose();
            }
        }
    }

    private static ClientSignalConfiguration ClientSignal(SimulatorSignalDefinition definition)
        => new(
            definition.SignalId,
            definition.DisplayName,
            definition.Kind == SignalKind.Digital ? ValueType.Digital : ValueType.Analog,
            definition.CommonAddress,
            definition.Ioa,
            [definition.Kind == SignalKind.Digital ? PointCatalog.DigitalTypeId : PointCatalog.AnalogTypeId],
            definition.Enabled);

    private static ClientEndpointConfiguration EndpointFor(
        string endpointId,
        int port,
        params SimulatorSignalDefinition[] definitions)
        => new(
            endpointId,
            "127.0.0.1",
            port,
            definitions.Select(ClientSignal).ToList());

    private static Iec104ConnectionOptions OptionsFor(
        ClientEndpointConfiguration endpoint,
        TimeSpan t3KeepAlive,
        TimeSpan? giTimeout = null,
        int maxRetries = 3,
        TimeSpan? retryBaseDelay = null,
        TimeSpan? retryMaxDelay = null)
    {
        ClientSignalConfiguration primary = endpoint.Signals[0];
        int typeId = primary.ExpectedKind == ValueType.Digital
            ? PointCatalog.DigitalTypeId
            : PointCatalog.AnalogTypeId;
        var point = new PointConfiguration(
            new SignalId(endpoint.EndpointId, primary.SignalId),
            primary.CommonAddress,
            primary.InformationObjectAddress,
            typeId,
            primary.ExpectedKind);
        return new Iec104ConnectionOptions
        {
            Host = endpoint.Host,
            Port = endpoint.Port,
            Point = point,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            StartDtTimeout = TimeSpan.FromSeconds(2),
            GiTimeout = giTimeout ?? TimeSpan.FromSeconds(5),
            T3KeepAlive = t3KeepAlive,
            MaxRetries = maxRetries,
            RetryBaseDelay = retryBaseDelay ?? TimeSpan.FromMilliseconds(100),
            RetryMaxDelay = retryMaxDelay ?? TimeSpan.FromMilliseconds(300),
            MaxQueuedSamples = 200,
        };
    }

    private static SimulatorConfig ThreeSignalConfig(int port)
        => ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS", initialValue: false),
                ConfigFactory.Digital(1002, "RTU-001.FEEDER-02.BREAKER.STATUS", initialValue: true),
                ConfigFactory.Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5, min: 0, max: 1000, decimals: 2),
            ],
            tcpPort: port);

    private static async Task StopClientAsync(Iec104EndpointClient client, SimulatorApplicationService service)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await client.DisconnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(8));
        await Wait.UntilAsync(
            () => service.GetStatus().ConnectedClients == 0,
            TimeSpan.FromSeconds(5),
            "server did not observe client disconnect");
    }

    [Fact]
    public async Task EndpointClient_StaysConnectedBeyondServerT1_NoUnwantedReconnect_AndSpontaneousStillDelivered()
    {
        // Default 17s proves stability past the lib60870 Server default T1=15s; the 5-minute acceptance soak is
        // the same test run with SCADA_IEC104_SOAK_SECONDS=300.
        int soakSeconds = 17;
        string? configured = Environment.GetEnvironmentVariable("SCADA_IEC104_SOAK_SECONDS");
        if (!string.IsNullOrWhiteSpace(configured) &&
            int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
            parsed > 0)
        {
            soakSeconds = parsed;
        }

        int port = Wait.GetFreePort();
        await using var env = new SimEnv("client-stability", port, ThreeSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        SimulatorConfig config = env.Service.GetConfig()!;
        SimulatorSignalDefinition digital = config.Signals.Single(s => s.Ioa == 1001);
        SimulatorSignalDefinition secondDigital = config.Signals.Single(s => s.Ioa == 1002);
        SimulatorSignalDefinition analog = config.Signals.Single(s => s.Kind == SignalKind.Analog);
        ClientEndpointConfiguration endpoint = EndpointFor("RTU-001", port, digital, secondDigital, analog);

        var log = new RecordingLog();
        var client = new Iec104EndpointClient(endpoint, OptionsFor(endpoint, TimeSpan.FromSeconds(5)), log)
        {
            InterrogationReason = "initial_connect",
        };
        var probe = new ClientProbe(client);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(soakSeconds + 30));
        try
        {
            await client.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);
            await Wait.UntilAsync(
                () => probe.Samples.Select(s => s.SignalId.PointId).Distinct().Count() >= 3,
                WaitTimeout,
                "three initial GI samples");

            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
            LogEntry sent = Assert.Single(log.Entries, e => e.EventName == "interrogation_sent");
            Assert.Equal("initial_connect", sent.Fields["reason"]);

            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(soakSeconds))
            {
                await Task.Delay(250, cts.Token);
                Assert.Equal(CommunicationState.Connected, client.State);
                Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
                Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
                Assert.Single(log.Entries, e => e.EventName == "interrogation_sent");
            }

            // Spontaneous values must still flow over the same connection without a new GI.
            env.Service.ApplyDigital(digital.SignalId, true);
            env.Service.ApplyAnalogText(analog.SignalId, "42.25");
            await probe.WaitForSampleAsync(
                s => s.SignalId.PointId == digital.SignalId && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);
            await probe.WaitForSampleAsync(
                s => s.SignalId.PointId == analog.SignalId && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);

            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
            Assert.Single(log.Entries, e => e.EventName == "interrogation_sent");
            Assert.DoesNotContain(probe.States, s => s is CommunicationState.Reconnecting or CommunicationState.Failed);
            Assert.False(log.HasEvent("decode_failed"));
            Assert.False(log.HasEvent("raw_message_handler_failed"));

            await StopClientAsync(client, env.Service);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task EndpointClient_MultiObjectGi_SendsOrderedIFrames_AcknowledgesBySFrameOnT2_AndRemainsConnected()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("client-sframe", port, ThreeSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        SimulatorConfig config = env.Service.GetConfig()!;
        SimulatorSignalDefinition digital = config.Signals.Single(s => s.Ioa == 1001);
        SimulatorSignalDefinition secondDigital = config.Signals.Single(s => s.Ioa == 1002);
        SimulatorSignalDefinition analog = config.Signals.Single(s => s.Kind == SignalKind.Analog);
        ClientEndpointConfiguration endpoint = EndpointFor("RTU-001", port, digital, secondDigital, analog);

        var trace = new ConcurrentQueue<Iec104SequenceTraceEntry>();
        var log = new RecordingLog();
        // T3=3s -> client APCI T2=2s, T1=6s, W=8. Four GI response I-frames must be acknowledged by T2.
        Iec104ConnectionOptions options = OptionsFor(endpoint, TimeSpan.FromSeconds(3));
        var client = new Iec104EndpointClient(
            endpoint,
            options,
            log,
            timeProvider: null,
            sequenceTrace: trace.Enqueue)
        {
            InterrogationReason = "initial_connect",
        };
        var probe = new ClientProbe(client);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await client.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);
            await Wait.UntilAsync(
                () => probe.Samples.Select(s => s.SignalId.PointId).Distinct().Count() == 3,
                WaitTimeout,
                "all three GI objects delivered");

            await Wait.UntilAsync(
                () => trace.Any(t => t.Direction == "tx" && t.FrameType == "S" && t.SFrameSent),
                TimeSpan.FromSeconds(6),
                "S-frame acknowledgment on T2");

            Iec104SequenceTraceEntry[] entries = trace.ToArray();
            Iec104SequenceTraceEntry[] rxI = entries
                .Where(t => t.Direction == "rx" && t.FrameType == "I")
                .OrderBy(t => t.Timestamp)
                .ToArray();
            Assert.True(rxI.Length >= 4, $"Expected activation confirm + multi-object data + termination I-frames, got {rxI.Length}.");
            Assert.Equal(Enumerable.Range(0, rxI.Length), rxI.Select(t => t.ReceiveSequenceNumber));
            Assert.All(rxI, t => Assert.Equal(1, t.SendSequenceNumber));
            Assert.Equal(Enumerable.Range(1, rxI.Length), rxI.Select(t => t.UnconfirmedIFrames));

            Iec104SequenceTraceEntry sFrame = Assert.Single(entries, t => t.Direction == "tx" && t.FrameType == "S");
            Assert.True(sFrame.SFrameSent);
            Assert.Equal("T2", sFrame.SFrameReason);
            Assert.Equal(rxI.Length, sFrame.ReceiveSequenceNumber);
            Assert.Equal(rxI.Length, sFrame.LastConfirmedReceiveSequenceNumber);
            Assert.Equal(0, sFrame.UnconfirmedIFrames);
            Assert.Single(entries.Select(t => t.ConnectionId).Distinct());
            Assert.All(entries, t => Assert.NotEqual(Guid.Empty.ToString("N"), t.ConnectionId));
            Assert.True(sFrame.Timestamp >= rxI[^1].Timestamp);
            Assert.Contains("s_frame_sent=True", sFrame.ToTraceLine(), StringComparison.Ordinal);

            Assert.Equal(CommunicationState.Connected, client.State);
            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
            Assert.Single(log.Entries, e => e.EventName == "interrogation_sent");
            Assert.False(log.HasEvent("decode_failed"));

            // The connection must stay usable after the S-frame.
            env.Service.ApplyDigital(digital.SignalId, true);
            await probe.WaitForSampleAsync(
                s => s.SignalId.PointId == digital.SignalId && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);
            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);

            await StopClientAsync(client, env.Service);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task AcquisitionRunner_GenuineDisconnect_ReconnectsOnce_OneGiPerConnection_WithExplicitReasons()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("client-reconnect", port, ThreeSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        SimulatorConfig config = env.Service.GetConfig()!;
        SimulatorSignalDefinition digital = config.Signals.Single(s => s.Ioa == 1001);
        SimulatorSignalDefinition secondDigital = config.Signals.Single(s => s.Ioa == 1002);
        SimulatorSignalDefinition analog = config.Signals.Single(s => s.Kind == SignalKind.Analog);
        ClientEndpointConfiguration endpoint = EndpointFor("RTU-001", port, digital, secondDigital, analog);

        var log = new RecordingLog();
        Iec104ConnectionOptions options = OptionsFor(
            endpoint,
            TimeSpan.FromSeconds(5),
            giTimeout: TimeSpan.FromSeconds(5),
            maxRetries: 10,
            retryBaseDelay: TimeSpan.FromMilliseconds(200),
            retryMaxDelay: TimeSpan.FromMilliseconds(500));

        int endpointConnected = 0;
        var runner = new AcquisitionRunner(
            () => new Iec104EndpointClient(endpoint, options, log)
            {
                InterrogationReason = Volatile.Read(ref endpointConnected) != 0 ? "reconnect" : "initial_connect",
            },
            options,
            log);
        var states = new ConcurrentQueue<RunnerStateChange>();
        var samples = new ConcurrentQueue<SignalSample>();
        runner.StateChanged += (_, change) =>
        {
            if (change.State == CommunicationState.Connected)
                Volatile.Write(ref endpointConnected, 1);
            states.Enqueue(change);
        };
        runner.SampleReceived += (_, sample) => samples.Enqueue(sample);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task<AcquisitionResult> runTask = runner.RunAsync(cts.Token);
        try
        {
            await Wait.UntilAsync(
                () => env.Service.GetStatus().ConnectedClients == 1 &&
                      log.Entries.Count(e => e.EventName == "interrogation_sent") == 1 &&
                      samples.Select(s => s.SignalId.PointId).Distinct().Count() == 3,
                TimeSpan.FromSeconds(15),
                "initial connection, one GI and one connection loop");

            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);

            // Force a genuine transport loss and bring the same RTU endpoint back.
            await env.Service.StopServerAsync();
            await Wait.UntilAsync(
                () => states.Any(c => c.State == CommunicationState.Reconnecting),
                TimeSpan.FromSeconds(10),
                "runner detects disconnect and schedules reconnect");
            Assert.True(await env.Service.StartServerAsync());

            await Wait.UntilAsync(
                () => log.Entries.Count(e => e.EventName == "interrogation_sent") >= 2 &&
                      env.Service.GetStatus().ConnectedClients == 1 &&
                      samples.Select(s => s.SignalId.PointId).Distinct().Count() == 3 &&
                      samples.Count >= 6,
                TimeSpan.FromSeconds(20),
                "one reconnect and one GI for the new connection");

            // Hold the reconnected session briefly to catch duplicate reconnect/GI loops.
            await Task.Delay(1200, cts.Token);

            LogEntry[] sent = log.Entries.Where(e => e.EventName == "interrogation_sent").ToArray();
            Assert.Equal(2, sent.Length);
            Assert.Equal("initial_connect", sent[0].Fields["reason"]);
            Assert.Equal("reconnect", sent[1].Fields["reason"]);
            string firstConnectionId = Assert.IsType<string>(sent[0].Fields["connection_id"]);
            string secondConnectionId = Assert.IsType<string>(sent[1].Fields["connection_id"]);
            Assert.False(string.IsNullOrWhiteSpace(firstConnectionId));
            Assert.False(string.IsNullOrWhiteSpace(secondConnectionId));
            Assert.NotEqual(firstConnectionId, secondConnectionId);
            foreach (LogEntry entry in sent)
            {
                Assert.Equal("RTU-001", entry.Fields["endpoint_id"]);
                Assert.Equal(1, Convert.ToInt32(entry.Fields["common_address"], CultureInfo.InvariantCulture));
                Assert.Equal(20, Convert.ToInt32(entry.Fields["qoi"], CultureInfo.InvariantCulture));
                Assert.True(DateTimeOffset.TryParse(
                    Assert.IsType<string>(entry.Fields["timestamp"]),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out _));
            }

            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            // The station server instance (and its counter) survives Stop/Start: exactly two GIs for two connections.
            Assert.Equal(2, env.Service.GetStatus().InterrogationCount);
            Assert.Equal(2, states.Count(s => s.State == CommunicationState.Connected));
            Assert.True(states.Count(s => s.State == CommunicationState.Reconnecting) >= 1);
            Assert.DoesNotContain(states, s => s.State == CommunicationState.Failed);
            Assert.False(log.HasEvent("decode_failed"));
            Assert.False(log.HasEvent("raw_message_handler_failed"));

            cts.Cancel();
            AcquisitionResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(AcquisitionResult.Stopped, result);
            Assert.Equal(0, env.Service.GetStatus().ConnectedClients);
        }
        finally
        {
            if (!cts.IsCancellationRequested)
                cts.Cancel();
            try
            {
                await runTask.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
            }
        }
    }
}
