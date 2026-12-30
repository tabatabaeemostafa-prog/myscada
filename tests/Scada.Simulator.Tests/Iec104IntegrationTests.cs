using System.Net;
using System.Net.Sockets;
using System.Reflection;
using lib60870.CS101;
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
/// In-process integration: <see cref="SimulatorApplicationService"/> (domain + storage + IEC 104 station server)
/// talking over loopback TCP to the real read-only <see cref="Iec104ClientAdapter"/> and to a raw lib60870 master
/// that observes exactly which ASDUs are put on the wire.
/// </summary>
public class Iec104IntegrationTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private static Iec104ConnectionOptions ClientOptions(int port, PointConfiguration point)
        => new()
        {
            Host = "127.0.0.1",
            Port = port,
            Point = point,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            StartDtTimeout = TimeSpan.FromSeconds(2),
            GiTimeout = TimeSpan.FromSeconds(2),
            T3KeepAlive = TimeSpan.FromSeconds(5),
            MaxRetries = 2,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50),
            RetryMaxDelay = TimeSpan.FromMilliseconds(150),
            MaxQueuedSamples = 200,
        };

    private sealed class SimEnv : IAsyncDisposable
    {
        public SimEnv(string prefix, int port, SimulatorConfig config, TimeSpan? autoSaveDelay = null)
        {
            Temp = new TempDir(prefix);
            ConfigPath = Temp.Combine("config", "simulator.config.json");
            StatePath = Temp.Combine("state", "simulator.state.json");
            Port = port;
            new SimulatorConfigStore().SaveAsync(ConfigPath, config).GetAwaiter().GetResult();
            Service = new SimulatorApplicationService(
                new SimulatorServiceOptions
                {
                    ConfigPath = ConfigPath,
                    StatePath = StatePath,
                    AutoSaveDelay = autoSaveDelay ?? TimeSpan.FromSeconds(30),
                },
                Log);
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

    private static async Task<SignalSample> ConnectAndInterrogateAsync(
        Iec104ClientAdapter client,
        ClientProbe probe,
        CancellationToken ct)
    {
        await client.ConnectAsync(ct).WaitAsync(WaitTimeout);
        Assert.Equal(CommunicationState.Connected, client.State);
        await client.RequestInitialValuesAsync(ct).WaitAsync(WaitTimeout);
        return await probe.WaitForSampleAsync(_ => true, WaitTimeout);
    }

    private static async Task StopClientAsync(Iec104ClientAdapter client, SimulatorApplicationService service, CancellationToken ct)
    {
        await client.DisconnectAsync(ct).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.NotEqual(CommunicationState.Connected, client.State);
        await Wait.UntilAsync(
            () => service.GetStatus().ConnectedClients == 0,
            TimeSpan.FromSeconds(5),
            $"server still reports {service.GetStatus().ConnectedClients} connected client(s) after disconnect");
    }

    private static SimulatorConfig TwoSignalConfig(int port)
        => ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS", initialValue: false, quality: "Good"),
                ConfigFactory.Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5, min: 0, max: 1000, decimals: 2, quality: "Good"),
            ],
            tcpPort: port,
            name: "Integration-Simulator");

    private static Iec104ClientAdapter ClientFor(int port, SimulatorSignalDefinition definition, RecordingLog log)
        => new(ClientOptions(port, SimulatorConfigValidator.ToPointConfiguration(definition)), log);

    [Fact]
    public async Task DigitalAndAnalog_GeneralInterrogation_SpontaneousChanges_QualityAndTimestamps()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("int-digital-analog", port, TwoSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));
        Assert.True(env.Service.GetStatus().IsRunning);

        SimulatorConfig config = env.Service.GetConfig()!;
        SimulatorSignalDefinition digitalDef = config.Signals.Single(s => s.Kind == SignalKind.Digital);
        SimulatorSignalDefinition analogDef = config.Signals.Single(s => s.Kind == SignalKind.Analog);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));

        // --- Digital: GI then spontaneous value + quality change ---
        var digitalClient = ClientFor(port, digitalDef, env.Log);
        try
        {
            var digitalProbe = new ClientProbe(digitalClient);
            SignalSample initial = await ConnectAndInterrogateAsync(digitalClient, digitalProbe, cts.Token);

            SignalState digitalState = env.Service.GetSignals().Single(s => s.Definition.SignalId == digitalDef.SignalId);
            Assert.Equal(SimulatorConfigValidator.ToPointConfiguration(digitalDef).SignalId, initial.SignalId);
            Assert.Equal(ValueType.Digital, initial.Value.Type);
            Assert.False(initial.Value.Digital);
            Assert.Equal(SignalQuality.Good, initial.Quality);
            Assert.Equal(SignalChangeReason.Initial, initial.ChangeReason);
            Assert.Equal(digitalState.SourceTimestamp, initial.SourceTimestamp);
            Assert.Equal(TimeSpan.Zero, initial.SourceTimestamp.Offset);
            Assert.True(initial.ReceiveTimestamp >= initial.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, initial.CommunicationState);

            await Wait.UntilAsync(
                () => env.Service.GetStatus().ConnectedClients == 1,
                TimeSpan.FromSeconds(5),
                "service did not report exactly one connected client after GI");
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);

            SignalChange digitalChange = env.Service.ApplyDigital(digitalDef.SignalId, true, "CommunicationLost");
            SignalSample spontaneous = await digitalProbe.WaitForSampleAsync(
                s => s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);

            Assert.Equal(SimulatorConfigValidator.ToPointConfiguration(digitalDef).SignalId, spontaneous.SignalId);
            Assert.True(spontaneous.Value.Digital);
            Assert.Equal(SignalQuality.Invalid | SignalQuality.NotTopical, spontaneous.Quality);
            Assert.Equal(digitalChange.ChangedAt, spontaneous.SourceTimestamp);
            Assert.Equal(TimeSpan.Zero, spontaneous.SourceTimestamp.Offset);
            Assert.True(spontaneous.ReceiveTimestamp >= spontaneous.SourceTimestamp);
            Assert.Equal(CommunicationState.Connected, spontaneous.CommunicationState);
            Assert.Equal(CommunicationState.Connected, digitalClient.State);
            Assert.DoesNotContain(digitalProbe.States, s => s is CommunicationState.Reconnecting or CommunicationState.Failed);

            // Quality-only change must also be sent spontaneously with the same value.
            SignalChange qualityChange = env.Service.ApplyQuality(digitalDef.SignalId, "Substituted");
            SignalSample qualitySample = await digitalProbe.WaitForSampleAsync(
                s => s.ChangeReason == SignalChangeReason.Spontaneous && s.Quality == SignalQuality.Substituted,
                WaitTimeout);
            Assert.True(qualitySample.Value.Digital);
            Assert.Equal(qualityChange.ChangedAt, qualitySample.SourceTimestamp);

            await StopClientAsync(digitalClient, env.Service, cts.Token);
        }
        finally
        {
            await digitalClient.DisposeAsync();
        }

        // --- Analog: GI then spontaneous value + quality change ---
        var analogClient = ClientFor(port, analogDef, env.Log);
        try
        {
            var analogProbe = new ClientProbe(analogClient);
            SignalSample initial = await ConnectAndInterrogateAsync(analogClient, analogProbe, cts.Token);

            SignalState analogState = env.Service.GetSignals().Single(s => s.Definition.SignalId == analogDef.SignalId);
            Assert.Equal(SimulatorConfigValidator.ToPointConfiguration(analogDef).SignalId, initial.SignalId);
            Assert.Equal(ValueType.Analog, initial.Value.Type);
            Assert.Equal(12.5, initial.Value.Analog, 4);
            Assert.Equal(SignalQuality.Good, initial.Quality);
            Assert.Equal(SignalChangeReason.Initial, initial.ChangeReason);
            Assert.Equal(analogState.SourceTimestamp, initial.SourceTimestamp);
            Assert.Equal(TimeSpan.Zero, initial.SourceTimestamp.Offset);

            SignalChange analogChange = env.Service.ApplyAnalogText(analogDef.SignalId, "42.25", "OutOfRange");
            SignalSample spontaneous = await analogProbe.WaitForSampleAsync(
                s => s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);

            Assert.Equal(SimulatorConfigValidator.ToPointConfiguration(analogDef).SignalId, spontaneous.SignalId);
            Assert.Equal(ValueType.Analog, spontaneous.Value.Type);
            Assert.Equal(42.25, spontaneous.Value.Analog, 3);
            Assert.Equal(SignalQuality.Overflow, spontaneous.Quality);
            Assert.Equal(analogChange.ChangedAt, spontaneous.SourceTimestamp);
            Assert.Equal(TimeSpan.Zero, spontaneous.SourceTimestamp.Offset);
            Assert.True(spontaneous.ReceiveTimestamp >= spontaneous.SourceTimestamp);

            // Quality preset "Stale" maps to NotTopical on the wire; the simulator keeps the preset name.
            SignalChange stale = env.Service.ApplyQuality(analogDef.SignalId, "Stale");
            SignalSample staleSample = await analogProbe.WaitForSampleAsync(
                s => s.ChangeReason == SignalChangeReason.Spontaneous && s.Quality == SignalQuality.NotTopical,
                WaitTimeout);
            Assert.Equal(42.25, staleSample.Value.Analog, 3);
            Assert.Equal(stale.ChangedAt, staleSample.SourceTimestamp);
            Assert.Equal("Stale", env.Service.GetSignals().Single(s => s.Definition.SignalId == analogDef.SignalId).Quality.Name);

            await StopClientAsync(analogClient, env.Service, cts.Token);
        }
        finally
        {
            await analogClient.DisposeAsync();
        }

        Assert.DoesNotContain(env.Log.Entries, e => e.Level == "Error");
        await env.Service.StopServerAsync();
        Assert.False(env.Service.GetStatus().IsRunning);
    }

    [Fact]
    public async Task DisconnectAndReconnect_ChangesMadeWhileDisconnected_AreDeliveredByNextInterrogation()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("int-reconnect", port, TwoSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));
        SimulatorSignalDefinition digitalDef = env.Service.GetConfig()!.Signals.Single(s => s.Kind == SignalKind.Digital);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));

        // First connection: GI, then disconnect.
        var firstClient = ClientFor(port, digitalDef, env.Log);
        try
        {
            var firstProbe = new ClientProbe(firstClient);
            SignalSample initial = await ConnectAndInterrogateAsync(firstClient, firstProbe, cts.Token);
            Assert.False(initial.Value.Digital);
            await StopClientAsync(firstClient, env.Service, cts.Token);
        }
        finally
        {
            await firstClient.DisposeAsync();
        }

        // Change while no client is connected: must not fail and must be visible in the next GI.
        env.Service.ApplyDigital(digitalDef.SignalId, true);
        env.Service.ApplyAnalogText(env.Service.GetConfig()!.Signals.Single(s => s.Kind == SignalKind.Analog).SignalId, "77.5");
        Assert.Equal(0, env.Service.GetStatus().ConnectedClients);

        // Second connection: GI returns the latest values and spontaneous updates keep flowing.
        var secondClient = ClientFor(port, digitalDef, env.Log);
        try
        {
            var secondProbe = new ClientProbe(secondClient);
            SignalSample reconnected = await ConnectAndInterrogateAsync(secondClient, secondProbe, cts.Token);
            Assert.True(reconnected.Value.Digital);
            Assert.Equal(SignalQuality.Good, reconnected.Quality);
            Assert.Equal(env.Service.GetSignals().Single(s => s.Definition.SignalId == digitalDef.SignalId).SourceTimestamp, reconnected.SourceTimestamp);

            env.Service.ApplyDigital(digitalDef.SignalId, false);
            SignalSample spontaneous = await secondProbe.WaitForSampleAsync(
                s => s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);
            Assert.False(spontaneous.Value.Digital);

            await StopClientAsync(secondClient, env.Service, cts.Token);
        }
        finally
        {
            await secondClient.DisposeAsync();
        }

        Assert.DoesNotContain(env.Log.Entries, e => e.Level == "Error");
    }

    [Fact]
    public async Task ServerStopAndStart_CleanlyClosesClients_AndAcceptsNewConnectionsOnSamePort()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("int-stop-start", port, TwoSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));
        SimulatorSignalDefinition digitalDef = env.Service.GetConfig()!.Signals.Single(s => s.Kind == SignalKind.Digital);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));

        var client = ClientFor(port, digitalDef, env.Log);
        try
        {
            var probe = new ClientProbe(client);
            SignalSample initial = await ConnectAndInterrogateAsync(client, probe, cts.Token);
            Assert.False(initial.Value.Digital);

            await env.Service.StopServerAsync();

            Assert.False(env.Service.GetStatus().IsRunning);
            Assert.Equal(0, env.Service.GetStatus().ConnectedClients);
            await client.WaitForDisconnectAsync(cts.Token).WaitAsync(WaitTimeout);
            Assert.NotEqual(CommunicationState.Connected, client.State);
            Assert.False(CanConnect(port));
        }
        finally
        {
            await client.DisposeAsync();
        }

        // A change while stopped is kept in memory; restarting on the same port serves it on GI.
        env.Service.ApplyDigital(digitalDef.SignalId, true);
        Assert.True(await env.Service.StartServerAsync());
        Assert.True(env.Service.GetStatus().IsRunning);

        var reconnectedClient = ClientFor(port, digitalDef, env.Log);
        try
        {
            var reconnectedProbe = new ClientProbe(reconnectedClient);
            SignalSample afterRestart = await ConnectAndInterrogateAsync(reconnectedClient, reconnectedProbe, cts.Token);
            Assert.True(afterRestart.Value.Digital);
            Assert.Equal(SignalChangeReason.Initial, afterRestart.ChangeReason);

            await StopClientAsync(reconnectedClient, env.Service, cts.Token);
        }
        finally
        {
            await reconnectedClient.DisposeAsync();
        }

        // Clean shutdown: stop and dispose must complete promptly and close the listener.
        await env.Service.StopServerAsync();
        await env.Service.DisposeAsync();
        Assert.False(CanConnect(port));
        Assert.DoesNotContain(env.Log.Entries, e => e.Level == "Error");
    }

    [Fact]
    public async Task RawMaster_GeneralInterrogation_100Signals_ChunkedAsdus_AllValues_NoUnsupportedTypes()
    {
        int port = Wait.GetFreePort();
        SimulatorConfig config = ConfigFactory.ManySignals(100, port);
        await using var env = new SimEnv("int-gi-100", port, config);
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        Assert.Equal(100, env.Service.GetStatus().TotalSignalCount);
        Assert.Equal(50, env.Service.GetStatus().DigitalCount);
        Assert.Equal(50, env.Service.GetStatus().AnalogCount);

        SimulatorConfig loaded = env.Service.GetConfig()!;
        var pointByKey = new Dictionary<(int Ca, int Ioa), (SimulatorSignalDefinition Definition, PointConfiguration Point)>();
        foreach (SimulatorSignalDefinition definition in loaded.Signals)
            pointByKey[(definition.CommonAddress, definition.Ioa)] = (definition, SimulatorConfigValidator.ToPointConfiguration(definition));

        using var master = new RawMaster(port);
        master.Connect();
        master.SendInterrogation(commonAddress: 1, qoi: 20);

        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Any(a =>
                a.TypeId == TypeID.C_IC_NA_1 &&
                a.Cot == CauseOfTransmission.ACTIVATION_TERMINATION),
            WaitTimeout,
            "general interrogation did not terminate (no ACT_TERM)");

        await Wait.UntilAsync(
            () => env.Service.GetStatus().ConnectedClients == 1,
            TimeSpan.FromSeconds(5),
            "service did not register the raw master connection");
        Assert.Equal(1, env.Service.GetStatus().InterrogationCount);

        IReadOnlyList<ASDU> asdus = master.ReceivedAsdus();
        var dataAsdus = new List<ASDU>();
        bool sawActCon = false;
        bool sawActTerm = false;
        foreach (ASDU asdu in asdus)
        {
            Assert.False(asdu.IsNegative, $"station sent a negative confirmation for TypeID {(int)asdu.TypeId}");
            Assert.False(asdu.IsTest, $"station sent a test ASDU for TypeID {(int)asdu.TypeId}");
            if (asdu.TypeId == TypeID.C_IC_NA_1)
            {
                Assert.Equal(1, asdu.Ca);
                if (asdu.Cot == CauseOfTransmission.ACTIVATION_CON)
                    sawActCon = true;
                else if (asdu.Cot == CauseOfTransmission.ACTIVATION_TERMINATION)
                    sawActTerm = true;
                else
                    Assert.Fail($"Unexpected interrogation control ASDU with COT {asdu.Cot}.");
                continue;
            }

            Assert.True(
                asdu.TypeId is TypeID.M_SP_TB_1 or TypeID.M_ME_TF_1,
                $"Station sent unsupported TypeID {(int)asdu.TypeId} on the wire.");
            Assert.Equal(1, asdu.Ca);
            Assert.Equal(CauseOfTransmission.INTERROGATED_BY_STATION, asdu.Cot);
            dataAsdus.Add(asdu);
        }

        Assert.True(sawActCon, "station did not acknowledge activation");
        Assert.True(sawActTerm, "station did not terminate the interrogation");
        Assert.NotEmpty(dataAsdus);

        // 50 digital + 50 analog objects cannot fit into two ASDUs: the station must chunk by TypeID.
        Assert.True(dataAsdus.Count > 2, $"Expected chunked GI ASDUs, got {dataAsdus.Count}.");
        Assert.Contains(dataAsdus, a => a.NumberOfElements > 1);
        Assert.Contains(dataAsdus, a => a.TypeId == TypeID.M_SP_TB_1);
        Assert.Contains(dataAsdus, a => a.TypeId == TypeID.M_ME_TF_1);

        var decoded = new Dictionary<(int Ca, int Ioa), SignalSample>();
        DateTimeOffset receiveTime = DateTimeOffset.UtcNow;
        foreach (ASDU asdu in dataAsdus)
        {
            foreach (((int Ca, int Ioa), (SimulatorSignalDefinition definition, PointConfiguration point)) in pointByKey)
            {
                if (asdu.Ca != point.CommonAddress || (int)asdu.TypeId != point.TypeId)
                    continue;

                if (Iec104AsduMapper.TryDecode(asdu, point, receiveTime, isFirstSample: false, out SignalSample? sample) && sample is not null)
                {
                    Assert.True(decoded.TryAdd((Ca, Ioa), sample), $"Duplicate object ca={Ca}, ioa={Ioa} in GI response.");
                    Assert.Equal(point.SignalId, sample.SignalId);
                    Assert.Equal(SignalQuality.Good, sample.Quality);
                    Assert.Equal(SignalChangeReason.Interrogated, sample.ChangeReason);
                    Assert.Equal(env.Service.GetSignals().Single(s => s.Definition.SignalId == definition.SignalId).SourceTimestamp, sample.SourceTimestamp);
                }
            }
        }

        Assert.Equal(100, decoded.Count);
        foreach (SimulatorSignalDefinition definition in loaded.Signals)
        {
            SignalSample sample = decoded[(definition.CommonAddress, definition.Ioa)];
            if (definition.Kind == SignalKind.Digital)
            {
                Assert.Equal(ValueType.Digital, sample.Value.Type);
                Assert.Equal(definition.InitialValue.Digital, sample.Value.Digital);
            }
            else
            {
                Assert.Equal(ValueType.Analog, sample.Value.Type);
                Assert.Equal(definition.InitialValue.Analog, sample.Value.Analog, 3);
            }
        }

        // Spontaneous change of one signal among 100 still produces a single-object spontaneous ASDU.
        SimulatorSignalDefinition changedDefinition = loaded.Signals[0];
        int before = master.ReceivedAsdus().Count;
        env.Service.ApplyDigital(changedDefinition.SignalId, !changedDefinition.InitialValue.Digital, "Bad");

        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Skip(before).Any(a =>
                a.TypeId == TypeID.M_SP_TB_1 && a.Cot == CauseOfTransmission.SPONTANEOUS),
            WaitTimeout,
            "station did not send a spontaneous ASDU for the changed signal");

        ASDU spontaneous = master.ReceivedAsdus().Skip(before).Single(a => a.Cot == CauseOfTransmission.SPONTANEOUS);
        Assert.Equal(1, spontaneous.NumberOfElements);
        Assert.Equal(changedDefinition.Ioa, spontaneous.GetElement(0).ObjectAddress);
        Assert.True(Iec104AsduMapper.TryDecode(
            spontaneous,
            pointByKey[(changedDefinition.CommonAddress, changedDefinition.Ioa)].Point,
            DateTimeOffset.UtcNow,
            isFirstSample: false,
            out SignalSample? changed));
        Assert.NotNull(changed);
        Assert.Equal(!changedDefinition.InitialValue.Digital, changed!.Value.Digital);
        Assert.Equal(SignalQuality.Invalid, changed.Quality);
        Assert.Equal(SignalChangeReason.Spontaneous, changed.ChangeReason);

        // The whole session stayed read-only: only data types and the interrogation control ASDU were ever received.
        Assert.All(
            master.ReceivedAsdus(),
            a => Assert.True(a.TypeId is TypeID.M_SP_TB_1 or TypeID.M_ME_TF_1 or TypeID.C_IC_NA_1));
        Assert.DoesNotContain(env.Log.Entries, e => e.Level == "Error");
    }

    [Fact]
    public async Task DisabledSignal_IsExcludedFromGeneralInterrogation_AndCannotBeChanged()
    {
        int port = Wait.GetFreePort();
        SimulatorSignalDefinition enabledDigital = ConfigFactory.Digital(1001, "RTU-001.ENABLED.DIGITAL", initialValue: true);
        SimulatorSignalDefinition disabledDigital = ConfigFactory.Digital(1002, "RTU-001.DISABLED.DIGITAL", initialValue: false, enabled: false);
        SimulatorSignalDefinition enabledAnalog = ConfigFactory.Analog(2001, "RTU-001.ENABLED.ANALOG", initialValue: 5.5);
        SimulatorConfig config = ConfigFactory.Config([enabledDigital, disabledDigital, enabledAnalog], tcpPort: port);
        await using var env = new SimEnv("int-disabled", port, config);

        // Even a persisted state for the disabled signal must not put it on the wire.
        await new SimulatorStateStore().SaveAsync(
            env.StatePath,
            new PersistedSimulatorState(
                1,
                DateTimeOffset.UtcNow,
                [
                    new PersistedSignalState(disabledDigital.SignalId, SignalValue.FromDigital(true), "Good", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                ]));

        Assert.True(await env.Service.InitializeAsync(autoStart: true));
        Assert.Equal(3, env.Service.GetStatus().TotalSignalCount);
        Assert.Equal(2, env.Service.GetStatus().ActiveSignalCount);
        Assert.True(env.Service.GetSignals().Single(s => s.Definition.SignalId == disabledDigital.SignalId).Value.Digital);

        var points = new Dictionary<int, PointConfiguration>
        {
            [1001] = SimulatorConfigValidator.ToPointConfiguration(enabledDigital),
            [1002] = SimulatorConfigValidator.ToPointConfiguration(disabledDigital),
            [2001] = SimulatorConfigValidator.ToPointConfiguration(enabledAnalog),
        };

        using var master = new RawMaster(port);
        master.Connect();
        master.SendInterrogation(1, 20);
        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Any(a => a.TypeId == TypeID.C_IC_NA_1 && a.Cot == CauseOfTransmission.ACTIVATION_TERMINATION),
            WaitTimeout,
            "GI did not terminate");

        IReadOnlyList<ASDU> asdus = master.ReceivedAsdus();
        var found = new HashSet<int>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (ASDU asdu in asdus.Where(a => a.TypeId is TypeID.M_SP_TB_1 or TypeID.M_ME_TF_1))
        {
            foreach ((int ioa, PointConfiguration point) in points)
            {
                if ((int)asdu.TypeId != point.TypeId)
                    continue;
                if (Iec104AsduMapper.TryDecode(asdu, point, now, isFirstSample: false, out SignalSample? sample) && sample is not null)
                    found.Add(ioa);
            }
        }

        Assert.Contains(1001, found);
        Assert.Contains(2001, found);
        Assert.DoesNotContain(1002, found);

        Assert.Throws<SignalValidationException>(() => env.Service.ApplyDigital(disabledDigital.SignalId, false));
        Assert.True(env.Service.GetSignals().Single(s => s.Definition.SignalId == disabledDigital.SignalId).Value.Digital);
        await Task.Delay(200);
        Assert.DoesNotContain(master.ReceivedAsdus(), a => a.Cot == CauseOfTransmission.SPONTANEOUS);
    }

    [Fact]
    public async Task RawMaster_RejectedInterrogations_AreNotAnswered_AndDoNotChangeState()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("int-rejected-gi", port, TwoSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        using var master = new RawMaster(port);
        master.Connect();

        // Wrong common address: must be rejected without ACT_CON, data or ACT_TERM.
        master.SendInterrogation(commonAddress: 999, qoi: 20);
        await Wait.UntilAsync(
            () => env.Log.Entries.Any(e => e.EventName == "interrogation_rejected" && Equals(e.Fields.GetValueOrDefault("ca"), 999)),
            WaitTimeout,
            "wrong-CA interrogation was not rejected/logged");
        await Task.Delay(200);
        Assert.Empty(master.ReceivedAsdus());
        Assert.Equal(0, env.Service.GetStatus().InterrogationCount);

        // Unsupported QOI on a configured CA: also rejected without reply.
        master.SendInterrogation(commonAddress: 1, qoi: 21);
        await Wait.UntilAsync(
            () => env.Log.Entries.Any(e => e.EventName == "interrogation_rejected" && Equals(e.Fields.GetValueOrDefault("qoi"), (byte)21)),
            WaitTimeout,
            "unsupported-QOI interrogation was not rejected/logged");
        await Task.Delay(200);
        Assert.Empty(master.ReceivedAsdus());
        Assert.Equal(0, env.Service.GetStatus().InterrogationCount);

        // A valid interrogation on the configured CA is still answered normally.
        master.SendInterrogation(commonAddress: 1, qoi: 20);
        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Any(a => a.TypeId == TypeID.C_IC_NA_1 && a.Cot == CauseOfTransmission.ACTIVATION_TERMINATION),
            WaitTimeout,
            "valid GI was not answered after rejected ones");
        Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
        Assert.Contains(master.ReceivedAsdus(), a => a.TypeId == TypeID.M_SP_TB_1 && a.Cot == CauseOfTransmission.INTERROGATED_BY_STATION);
        Assert.Contains(master.ReceivedAsdus(), a => a.TypeId == TypeID.M_ME_TF_1 && a.Cot == CauseOfTransmission.INTERROGATED_BY_STATION);
    }

    [Fact]
    public async Task RawMaster_CommandAsdu_IsRejectedWithoutStateChangeOrPositiveConfirmation()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("int-command-rejected", port, TwoSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));
        SimulatorSignalDefinition digitalDef = env.Service.GetConfig()!.Signals.Single(s => s.Kind == SignalKind.Digital);

        using var master = new RawMaster(port);
        master.Connect();
        master.SendInterrogation(1, 20);
        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Any(a => a.TypeId == TypeID.C_IC_NA_1 && a.Cot == CauseOfTransmission.ACTIVATION_TERMINATION),
            WaitTimeout,
            "initial GI did not terminate");

        var command = master.CreateAsdu(CauseOfTransmission.ACTIVATION, 1);
        Assert.True(command.AddInformationObject(new SingleCommand(digitalDef.Ioa, true, false, 0)));
        master.SendAsdu(command);

        await Wait.UntilAsync(
            () => env.Log.Entries.Any(e => e.EventName == "inbound_asdu_rejected" && Equals(e.Fields.GetValueOrDefault("type_id"), (int)TypeID.C_SC_NA_1)),
            WaitTimeout,
            "command ASDU was not rejected/logged by the station");
        await Task.Delay(250);

        // The station never changes a signal because of an inbound command and never sends a spontaneous update.
        Assert.False(env.Service.GetSignals().Single(s => s.Definition.SignalId == digitalDef.SignalId).Value.Digital);
        Assert.DoesNotContain(master.ReceivedAsdus(), a => a.Cot == CauseOfTransmission.SPONTANEOUS);
        Assert.DoesNotContain(
            master.ReceivedAsdus(),
            a => a.TypeId == TypeID.C_SC_NA_1 && a.Cot == CauseOfTransmission.ACTIVATION_CON && !a.IsNegative);
    }

    [Fact]
    public async Task RawMaster_ChangesDuringInterrogation_SendOnlySingleObjectSpontaneousAsdus()
    {
        int port = Wait.GetFreePort();
        var signals = new List<SimulatorSignalDefinition>();
        for (int i = 0; i < 100; i++)
            signals.Add(ConfigFactory.Digital(1001 + i, $"RTU-001.FEEDER-{i + 1:D3}.BREAKER.STATUS", initialValue: false));
        await using var env = new SimEnv("int-gi-concurrent", port, ConfigFactory.Config(signals, tcpPort: port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));
        SimulatorConfig config = env.Service.GetConfig()!;

        using var master = new RawMaster(port);
        master.Connect();
        master.SendInterrogation(1, 20);
        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Any(a => a.TypeId == TypeID.C_IC_NA_1 && a.Cot == CauseOfTransmission.ACTIVATION_TERMINATION),
            WaitTimeout,
            "initial GI did not terminate");
        await Wait.UntilAsync(
            () => env.Service.GetStatus().ConnectedClients == 1,
            WaitTimeout,
            "station did not register the active connection");

        // Send a second GI for all 100 points and change five points concurrently. Each changed point must produce
        // exactly one single-object spontaneous ASDU (no full-station follow-up and no duplicate per change).
        master.SendInterrogation(1, 20);
        Task changes = Task.Run(() =>
        {
            for (int i = 0; i < 5; i++)
                env.Service.ApplyDigital(config.Signals[i].SignalId, true);
        });
        await changes.WaitAsync(WaitTimeout);

        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Count(a => a.Cot == CauseOfTransmission.SPONTANEOUS) >= 5,
            WaitTimeout,
            "spontaneous ASDUs were not received for the five changes");
        await Wait.UntilAsync(
            () => master.ReceivedAsdus().Count(a => a.TypeId == TypeID.C_IC_NA_1 && a.Cot == CauseOfTransmission.ACTIVATION_TERMINATION) >= 2,
            WaitTimeout,
            "second GI did not terminate");
        await Task.Delay(200);

        ASDU[] spontaneous = master.ReceivedAsdus().Where(a => a.Cot == CauseOfTransmission.SPONTANEOUS).ToArray();
        Assert.Equal(5, spontaneous.Length);
        Assert.All(spontaneous, asdu => Assert.Equal(1, asdu.NumberOfElements));
    }

    [Fact]
    public void PublicSurface_HasNoCommandWriteSetpointOrControlMembers()
    {
        string[] forbiddenTerms = ["command", "write", "setpoint", "control", "execute"];
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var serviceMembers = typeof(SimulatorApplicationService)
            .GetMembers(flags)
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var stationMembers = typeof(Iec104StationServer)
            .GetMembers(flags)
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var clientMembers = typeof(ISignalClient)
            .GetMembers()
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (string member in serviceMembers.Concat(stationMembers).Concat(clientMembers))
        {
            foreach (string term in forbiddenTerms)
            {
                Assert.False(
                    member.Contains(term, StringComparison.OrdinalIgnoreCase),
                    $"Public member '{member}' looks like a command/write API ('{term}'); the simulator is read-only.");
            }
        }

        // The simulator application/domain assemblies must not reference command/write protocol types at all.
        Assembly simulatorAssembly = typeof(SimulatorApplicationService).Assembly;
        Assert.DoesNotContain(
            simulatorAssembly.GetTypes().Select(t => t.Name),
            name => name.Contains("Command", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Setpoint", StringComparison.OrdinalIgnoreCase));
    }

    private static bool CanConnect(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(IPAddress.Loopback, port);
            if (!task.Wait(TimeSpan.FromMilliseconds(300)))
                return false;

            return client.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
