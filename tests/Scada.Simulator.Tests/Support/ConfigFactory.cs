using Scada.Core;
using Scada.Simulator.Domain;

namespace Scada.Simulator.Tests.Support;

/// <summary>Builders for valid simulator configuration documents used across domain, persistence and integration tests.</summary>
internal static class ConfigFactory
{
    public static SimulatorSignalDefinition Digital(
        int ioa,
        string? signalId = null,
        bool initialValue = false,
        int commonAddress = 1,
        bool enabled = true,
        string quality = "Good")
    {
        return new SimulatorSignalDefinition(
            signalId ?? $"RTU-001.DIGITAL.{ioa}",
            $"Digital {ioa}",
            SignalKind.Digital,
            commonAddress,
            ioa,
            PointCatalog.DigitalTypeId,
            SignalValue.FromDigital(initialValue),
            null,
            null,
            0,
            SignalQualitySelection.Parse(quality),
            enabled);
    }

    public static SimulatorSignalDefinition Analog(
        int ioa,
        string? signalId = null,
        double initialValue = 0d,
        double min = 0d,
        double max = 1000d,
        int decimals = 2,
        int commonAddress = 1,
        bool enabled = true,
        string quality = "Good")
    {
        return new SimulatorSignalDefinition(
            signalId ?? $"RTU-001.ANALOG.{ioa}",
            $"Analog {ioa}",
            SignalKind.Analog,
            commonAddress,
            ioa,
            PointCatalog.AnalogTypeId,
            SignalValue.FromAnalog(initialValue),
            min,
            max,
            decimals,
            SignalQualitySelection.Parse(quality),
            enabled);
    }

    public static SimulatorConfig Config(
        IEnumerable<SimulatorSignalDefinition> signals,
        int tcpPort = 2404,
        SimulatorAddressRanges? ranges = null,
        SimulatorScenarioOptions? scenario = null,
        string name = "Test-Simulator",
        string bindAddress = "127.0.0.1")
    {
        return new SimulatorConfig(
            SimulatorConfig.CurrentSchemaVersion,
            name,
            bindAddress,
            tcpPort,
            ranges ?? SimulatorAddressRanges.Default,
            scenario ?? SimulatorScenarioOptions.Default,
            signals.ToList());
    }

    /// <summary>Builds <paramref name="count"/> signals alternating Digital (1001+) and Analog (2001+), with CA 1.</summary>
    public static SimulatorConfig ManySignals(int count, int tcpPort = 2404, bool scenarioEnabled = false, int scenarioIntervalMs = 1000)
    {
        var signals = new List<SimulatorSignalDefinition>(count);
        int digital = 0;
        int analog = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                digital++;
                signals.Add(Digital(1000 + digital, $"RTU-001.FEEDER-{digital:D3}.BREAKER.STATUS", initialValue: digital % 2 == 0));
            }
            else
            {
                analog++;
                signals.Add(Analog(2000 + analog, $"RTU-001.FEEDER-{analog:D3}.CURRENT_A", initialValue: analog));
            }
        }

        return Config(signals, tcpPort, scenario: new SimulatorScenarioOptions(scenarioEnabled, scenarioIntervalMs));
    }
}
