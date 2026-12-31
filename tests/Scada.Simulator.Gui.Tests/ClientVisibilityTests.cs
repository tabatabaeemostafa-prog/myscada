using Scada.Core;
using Scada.Protocol.Iec104;
using Scada.RtuSimulator.ViewModels;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Gui.Tests;

/// <summary>
/// Verifies that Digital and Analog changes made through the RTU Simulator GUI ViewModel are delivered to the
/// config-driven read-only <see cref="Iec104EndpointClient"/> on one connection with one general interrogation.
/// </summary>
public class ClientVisibilityTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private sealed class SampleCollector
    {
        private readonly object _gate = new();
        private readonly List<SignalSample> _samples = new();

        public SampleCollector(ISignalClient client)
        {
            client.SampleReceived += (_, sample) =>
            {
                lock (_gate)
                    _samples.Add(sample);
            };
        }

        public SignalSample[] Snapshot()
        {
            lock (_gate)
                return _samples.ToArray();
        }

        public async Task<SignalSample> WaitForAsync(Func<SignalSample, bool> predicate, string because)
        {
            await TestWait.UntilAsync(
                () => Snapshot().Any(predicate),
                WaitTimeout,
                because);
            return Snapshot().First(predicate);
        }
    }

    [Fact]
    public async Task GuiDigitalAndAnalogChanges_AreDeliveredToOneClientConnection()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("gui-client-visibility", TestConfig.TwoSignals(port), port);
        var service = new SimulatorApplicationService(new SimulatorServiceOptions
        {
            ConfigPath = env.ConfigPath,
            StatePath = env.StatePath,
            AutoSaveDelay = TimeSpan.FromSeconds(30),
        });
        await using var _ = service;
        var vm = new MainWindowViewModel(service);
        await vm.InitializeAsync();

        ClientEndpointConfiguration endpoint = new(
            "RTU-001",
            "127.0.0.1",
            port,
            [
                new ClientSignalConfiguration(
                    "RTU-001.FEEDER-01.BREAKER.STATUS",
                    "Digital 1001",
                    ValueType.Digital,
                    1,
                    1001,
                    [PointCatalog.DigitalTypeId],
                    true),
                new ClientSignalConfiguration(
                    "RTU-001.FEEDER-01.CURRENT_A",
                    "Analog 2001",
                    ValueType.Analog,
                    1,
                    2001,
                    [PointCatalog.AnalogTypeId],
                    true),
            ]);
        var options = new Iec104ConnectionOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Point = new PointConfiguration(
                new SignalId("RTU-001", "RTU-001.FEEDER-01.BREAKER.STATUS"),
                1,
                1001,
                PointCatalog.DigitalTypeId,
                ValueType.Digital),
            ConnectTimeout = TimeSpan.FromSeconds(2),
            StartDtTimeout = TimeSpan.FromSeconds(2),
            GiTimeout = TimeSpan.FromSeconds(2),
            T3KeepAlive = TimeSpan.FromSeconds(5),
            MaxRetries = 1,
            MaxQueuedSamples = 100,
        };

        var client = new Iec104EndpointClient(endpoint, options, NullPhase0Log.Instance);
        var collector = new SampleCollector(client);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            await client.ConnectAsync(cts.Token).WaitAsync(WaitTimeout);
            await client.RequestInitialValuesAsync(cts.Token).WaitAsync(WaitTimeout);

            await collector.WaitForAsync(
                s => s.SignalId.PointId == "RTU-001.FEEDER-01.BREAKER.STATUS",
                "initial digital sample");
            await collector.WaitForAsync(
                s => s.SignalId.PointId == "RTU-001.FEEDER-01.CURRENT_A",
                "initial analog sample");

            // Change the digital signal through the GUI ViewModel command.
            SignalRowViewModel digitalRow = vm.Signals.Single(r => r.IsDigital);
            vm.SelectedSignal = digitalRow;
            vm.SelectedDigitalOption = DigitalDisplay.TrueText;
            vm.SelectedQuality = "CommunicationLost";
            Assert.True(vm.ApplyCommand.CanExecute(null));
            vm.ApplyCommand.Execute(null);
            await TestWait.UntilAsync(
                () => digitalRow.ValueText == "CLOSED (True)" && !vm.ApplyCommand.IsRunning,
                WaitTimeout,
                "GUI digital apply did not complete");

            SignalSample digital = await collector.WaitForAsync(
                s => s.SignalId.PointId == "RTU-001.FEEDER-01.BREAKER.STATUS"
                     && s.ChangeReason == SignalChangeReason.Spontaneous
                     && s.Value.Digital,
                "spontaneous digital sample after GUI change");
            Assert.Equal(SignalQuality.Invalid | SignalQuality.NotTopical, digital.Quality);

            // Change the analog signal through the GUI ViewModel command.
            SignalRowViewModel analogRow = vm.Signals.Single(r => r.IsAnalog);
            vm.SelectedSignal = analogRow;
            vm.AnalogInput = "55.25";
            vm.SelectedQuality = "OutOfRange";
            Assert.True(vm.ApplyCommand.CanExecute(null));
            vm.ApplyCommand.Execute(null);
            await TestWait.UntilAsync(
                () => analogRow.ValueText == "55.25" && !vm.ApplyCommand.IsRunning,
                WaitTimeout,
                "GUI analog apply did not complete");

            SignalSample analog = await collector.WaitForAsync(
                s => s.SignalId.PointId == "RTU-001.FEEDER-01.CURRENT_A"
                     && s.ChangeReason == SignalChangeReason.Spontaneous
                     && Math.Abs(s.Value.Analog - 55.25) < 0.001,
                "spontaneous analog sample after GUI change");
            Assert.Equal(SignalQuality.Overflow, analog.Quality);

            Assert.Equal(1, service.GetStatus().ConnectedClients);
            Assert.Equal(1, service.GetStatus().InterrogationCount);

            await client.DisconnectAsync(cts.Token).WaitAsync(WaitTimeout);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }
}
