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
/// In-process integration of the config-driven read-only <see cref="Iec104EndpointClient"/> against the real
/// <see cref="SimulatorApplicationService"/> / <see cref="Iec104StationServer"/>: multi-signal GI, multi-endpoint
/// mapping, 1/2/10/100 signals and shared/simulator-only/client-only signal behavior.
/// </summary>
public class ClientEndpointIntegrationTests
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

    private static ClientSignalConfiguration ClientSignal(
        SimulatorSignalDefinition definition,
        string? clientSignalId = null,
        bool? enabled = null)
    {
        ValueType kind = definition.Kind == SignalKind.Digital ? ValueType.Digital : ValueType.Analog;
        int typeId = kind == ValueType.Digital ? PointCatalog.DigitalTypeId : PointCatalog.AnalogTypeId;
        return new ClientSignalConfiguration(
            clientSignalId ?? definition.SignalId,
            definition.DisplayName,
            kind,
            definition.CommonAddress,
            definition.Ioa,
            [typeId],
            enabled ?? definition.Enabled);
    }

    private static ClientEndpointConfiguration EndpointFor(
        string endpointId,
        int port,
        params (SimulatorSignalDefinition Definition, string? ClientId)[] signals)
    {
        return new ClientEndpointConfiguration(
            endpointId,
            "127.0.0.1",
            port,
            signals.Select(s => ClientSignal(s.Definition, s.ClientId)).ToList());
    }

    private static Iec104ConnectionOptions OptionsFor(ClientEndpointConfiguration endpoint)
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
            GiTimeout = TimeSpan.FromSeconds(3),
            T3KeepAlive = TimeSpan.FromSeconds(5),
            MaxRetries = 1,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50),
            RetryMaxDelay = TimeSpan.FromMilliseconds(150),
            MaxQueuedSamples = 200,
        };
    }

    private static Iec104EndpointClient CreateClient(
        ClientEndpointConfiguration endpoint,
        RecordingLog log,
        out ClientProbe probe)
    {
        var client = new Iec104EndpointClient(endpoint, OptionsFor(endpoint), log);
        probe = new ClientProbe(client);
        return client;
    }

    private static async Task StopClientAsync(Iec104EndpointClient client, SimulatorApplicationService service)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await client.DisconnectAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(8));
        await Wait.UntilAsync(
            () => service.GetStatus().ConnectedClients == 0,
            TimeSpan.FromSeconds(5),
            "server did not observe client disconnect");
    }

    private static SimulatorConfig TwoSignalConfig(int port)
        => ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS", initialValue: false),
                ConfigFactory.Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5, min: 0, max: 1000, decimals: 2),
            ],
            tcpPort: port);

    [Fact]
    public async Task EndpointClient_MixedDigitalAndAnalog_SingleGi_SingleConnection_AndSpontaneousChanges()
    {
        int port = Wait.GetFreePort();
        await using var env = new SimEnv("client-mixed", port, TwoSignalConfig(port));
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        SimulatorConfig config = env.Service.GetConfig()!;
        SimulatorSignalDefinition digital = config.Signals.Single(s => s.Kind == SignalKind.Digital);
        SimulatorSignalDefinition analog = config.Signals.Single(s => s.Kind == SignalKind.Analog);
        ClientEndpointConfiguration endpoint = EndpointFor(
            "RTU-001",
            port,
            (digital, null),
            (analog, null));

        var log = new RecordingLog();
        Iec104EndpointClient client = CreateClient(endpoint, log, out ClientProbe probe);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            await client.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);

            await Wait.UntilAsync(() => probe.Samples.Length >= 2, WaitTimeout, "initial digital+analog samples");
            SignalSample digitalInitial = probe.Samples.Single(s => s.SignalId.PointId == digital.SignalId);
            SignalSample analogInitial = probe.Samples.Single(s => s.SignalId.PointId == analog.SignalId);
            Assert.Equal(ValueType.Digital, digitalInitial.Value.Type);
            Assert.False(digitalInitial.Value.Digital);
            Assert.Equal(SignalQuality.Good, digitalInitial.Quality);
            Assert.Equal(ValueType.Analog, analogInitial.Value.Type);
            Assert.Equal(12.5, analogInitial.Value.Analog, 4);
            Assert.Equal(SignalQuality.Good, analogInitial.Quality);
            Assert.Equal("RTU-001", digitalInitial.SignalId.RtuId);

            await Wait.UntilAsync(
                () => env.Service.GetStatus().ConnectedClients == 1,
                TimeSpan.FromSeconds(5),
                "exactly one connection for the endpoint");
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);

            SignalChange digitalChange = env.Service.ApplyDigital(digital.SignalId, true);
            SignalChange analogChange = env.Service.ApplyAnalogText(analog.SignalId, "42.25", "OutOfRange");

            SignalSample digitalSpontaneous = await probe.WaitForSampleAsync(
                s => s.SignalId.PointId == digital.SignalId && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);
            SignalSample analogSpontaneous = await probe.WaitForSampleAsync(
                s => s.SignalId.PointId == analog.SignalId && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);

            Assert.True(digitalSpontaneous.Value.Digital);
            Assert.Equal(digitalChange.ChangedAt, digitalSpontaneous.SourceTimestamp);
            Assert.Equal(42.25, analogSpontaneous.Value.Analog, 3);
            Assert.Equal(SignalQuality.Overflow, analogSpontaneous.Quality);
            Assert.Equal(analogChange.ChangedAt, analogSpontaneous.SourceTimestamp);

            // A single connection and a single GI for the whole endpoint, not one per signal.
            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
            Assert.DoesNotContain(probe.States, s => s is CommunicationState.Reconnecting or CommunicationState.Failed);
            Assert.False(log.HasEvent("decode_failed"));
            Assert.False(log.HasEvent("unmapped_signal"));
            Assert.False(log.HasEvent("type_mismatch"));

            IReadOnlyDictionary<ClientSignalAddressKey, ClientSignalSnapshot> operational = client.OperationalStateSnapshot();
            Assert.Equal(2, operational.Count);
            Assert.Empty(client.TestStateSnapshot());

            await StopClientAsync(client, env.Service);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task TwoEndpoints_SameCaAndIoa_MapToEachEndpointIndependently_WithOneConnectionAndGiEach()
    {
        int portA = Wait.GetFreePort();
        int portB = Wait.GetFreePort();
        await using var envA = new SimEnv("client-multi-a", portA, TwoSignalConfig(portA));
        await using var envB = new SimEnv("client-multi-b", portB, TwoSignalConfig(portB));
        Assert.True(await envA.Service.InitializeAsync(autoStart: true));
        Assert.True(await envB.Service.InitializeAsync(autoStart: true));

        SimulatorConfig configA = envA.Service.GetConfig()!;
        SimulatorConfig configB = envB.Service.GetConfig()!;
        SimulatorSignalDefinition aDigital = configA.Signals.Single(s => s.Kind == SignalKind.Digital);
        SimulatorSignalDefinition aAnalog = configA.Signals.Single(s => s.Kind == SignalKind.Analog);
        SimulatorSignalDefinition bDigital = configB.Signals.Single(s => s.Kind == SignalKind.Digital);
        SimulatorSignalDefinition bAnalog = configB.Signals.Single(s => s.Kind == SignalKind.Analog);

        // Both endpoints use the same (CA=1, IOA=1001/2001), mapped by (endpointId, CA, IOA).
        ClientEndpointConfiguration endpointA = EndpointFor(
            "EP-A", portA, (aDigital, "EP-A.DIG"), (aAnalog, "EP-A.ANA"));
        ClientEndpointConfiguration endpointB = EndpointFor(
            "EP-B", portB, (bDigital, "EP-B.DIG"), (bAnalog, "EP-B.ANA"));

        var log = new RecordingLog();
        Iec104EndpointClient clientA = CreateClient(endpointA, log, out ClientProbe probeA);
        Iec104EndpointClient clientB = CreateClient(endpointB, log, out ClientProbe probeB);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            await clientA.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await clientB.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await clientA.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);
            await clientB.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);

            await Wait.UntilAsync(() => probeA.Samples.Length >= 2, WaitTimeout, "endpoint A initial samples");
            await Wait.UntilAsync(() => probeB.Samples.Length >= 2, WaitTimeout, "endpoint B initial samples");

            Assert.All(probeA.Samples, s => Assert.Equal("EP-A", s.SignalId.RtuId));
            Assert.All(probeB.Samples, s => Assert.Equal("EP-B", s.SignalId.RtuId));
            Assert.Equal(["EP-A.ANA", "EP-A.DIG"], probeA.Samples.Select(s => s.SignalId.PointId).Order());
            Assert.Equal(["EP-B.ANA", "EP-B.DIG"], probeB.Samples.Select(s => s.SignalId.PointId).Order());

            Assert.Equal(1, envA.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, envB.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, envA.Service.GetStatus().InterrogationCount);
            Assert.Equal(1, envB.Service.GetStatus().InterrogationCount);

            envA.Service.ApplyDigital(aDigital.SignalId, true);
            envB.Service.ApplyAnalogText(bAnalog.SignalId, "77.5");

            SignalSample aChanged = await probeA.WaitForSampleAsync(
                s => s.SignalId.PointId == "EP-A.DIG" && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);
            SignalSample bChanged = await probeB.WaitForSampleAsync(
                s => s.SignalId.PointId == "EP-B.ANA" && s.ChangeReason == SignalChangeReason.Spontaneous,
                WaitTimeout);

            Assert.True(aChanged.Value.Digital);
            Assert.Equal(77.5, bChanged.Value.Analog, 3);
            Assert.Equal(1, envA.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, envB.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, envA.Service.GetStatus().InterrogationCount);
            Assert.Equal(1, envB.Service.GetStatus().InterrogationCount);
            Assert.False(log.HasEvent("decode_failed"));
            Assert.False(log.HasEvent("unmapped_signal"));
            Assert.False(log.HasEvent("type_mismatch"));

            await StopClientAsync(clientA, envA.Service);
            await StopClientAsync(clientB, envB.Service);
        }
        finally
        {
            await clientA.DisposeAsync();
            await clientB.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(100)]
    public async Task EndpointClient_DeliversAllConfiguredSignals_ForOneGi_For1_2_10_100Signals(int count)
    {
        int port = Wait.GetFreePort();
        SimulatorConfig simulatorConfig = ConfigFactory.ManySignals(count, port);
        await using var env = new SimEnv($"client-count-{count}", port, simulatorConfig);
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        SimulatorConfig config = env.Service.GetConfig()!;
        ClientEndpointConfiguration endpoint = EndpointFor(
            "RTU-001",
            port,
            config.Signals.Select(s => (s, (string?)null)).ToArray());

        var log = new RecordingLog();
        Iec104EndpointClient client = CreateClient(endpoint, log, out ClientProbe probe);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await client.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);

            await Wait.UntilAsync(
                () => probe.Samples.Select(s => s.SignalId.PointId).Distinct().Count() >= count,
                TimeSpan.FromSeconds(20),
                $"all {count} initial samples");

            SignalSample[] samples = probe.Samples;
            Assert.Equal(count, samples.Select(s => s.SignalId.PointId).Distinct().Count());
            Assert.Equal(
                config.Signals.Select(s => s.SignalId).Order(),
                samples.Select(s => s.SignalId.PointId).Distinct().Order());

            foreach (SimulatorSignalDefinition definition in config.Signals)
            {
                SignalSample sample = samples.First(s => s.SignalId.PointId == definition.SignalId);
                Assert.Equal(definition.Kind == SignalKind.Digital ? ValueType.Digital : ValueType.Analog, sample.Value.Type);
                Assert.Equal(definition.InitialValue.ToDisplayString(), sample.Value.ToDisplayString());
                Assert.Equal(definition.CommonAddress, endpoint.Signals.Single(s => s.SignalId == definition.SignalId).CommonAddress);
                Assert.Equal(definition.Ioa, endpoint.Signals.Single(s => s.SignalId == definition.SignalId).InformationObjectAddress);
            }

            Assert.Equal(1, env.Service.GetStatus().ConnectedClients);
            Assert.Equal(1, env.Service.GetStatus().InterrogationCount);
            Assert.False(log.HasEvent("decode_failed"));
            Assert.False(log.HasEvent("unmapped_signal"));
            Assert.False(log.HasEvent("type_mismatch"));

            await StopClientAsync(client, env.Service);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task SharedSimOnlyAndClientOnlySignals_UnmappedSimSignalLogged_ClientOnlyNotEmitted()
    {
        int port = Wait.GetFreePort();
        SimulatorConfig simulatorConfig = ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.SHARED", initialValue: false),
                ConfigFactory.Digital(1002, "RTU-001.SIM-ONLY", initialValue: true),
            ],
            tcpPort: port);
        await using var env = new SimEnv("client-shared-only", port, simulatorConfig);
        Assert.True(await env.Service.InitializeAsync(autoStart: true));

        SimulatorConfig config = env.Service.GetConfig()!;
        SimulatorSignalDefinition shared = config.Signals.Single(s => s.SignalId == "RTU-001.SHARED");
        var clientOnly = ConfigFactory.Digital(3001, "RTU-001.CLIENT-ONLY", initialValue: false);
        ClientEndpointConfiguration endpoint = EndpointFor(
            "RTU-001",
            port,
            (shared, "CLIENT.SHARED"),
            (clientOnly, "CLIENT.ONLY"));

        var log = new RecordingLog();
        Iec104EndpointClient client = CreateClient(endpoint, log, out ClientProbe probe);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await client.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);

            await Wait.UntilAsync(
                () => probe.Samples.Any(s => s.SignalId.PointId == "CLIENT.SHARED"),
                WaitTimeout,
                "shared signal sample");
            await Wait.UntilAsync(
                () => log.Entries.Any(e => e.EventName == "unmapped_signal"),
                WaitTimeout,
                "unmapped_signal log for simulator-only signal");

            Assert.DoesNotContain(probe.Samples, s => s.SignalId.PointId == "CLIENT.ONLY");
            Assert.Single(probe.Samples);
            Assert.False(probe.Samples[0].Value.Digital);

            LogEntry unmapped = log.Entries.Single(e => e.EventName == "unmapped_signal");
            Assert.Equal(1002, Convert.ToInt32(unmapped.Fields["ioa"], System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal("RTU-001", unmapped.Fields["endpoint_id"]);
            Assert.Equal("unknown_endpoint_ca_ioa", unmapped.Fields["reason"]);
            Assert.Equal("n/a", unmapped.Fields["signal_id"]);
            Assert.False(log.HasEvent("decode_failed"));
            Assert.False(log.HasEvent("type_mismatch"));

            await StopClientAsync(client, env.Service);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }
}
