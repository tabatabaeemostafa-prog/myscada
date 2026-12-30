using System.Reflection;
using Scada.Core;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;
using Scada.Simulator.Tests.Support;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Tests;

public class SignalCountTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(100)]
    public async Task Config_WithVariableSignalCount_LoadsAndAppliesIndependently(int count)
    {
        using var temp = new TempDir($"count-{count}");
        string configPath = temp.Combine("config", "simulator.config.json");
        string statePath = temp.Combine("state", "simulator.state.json");
        SimulatorConfig config = BuildMixedConfig(count);
        await new SimulatorConfigStore().SaveAsync(configPath, config);

        await using var service = new SimulatorApplicationService(new SimulatorServiceOptions
        {
            ConfigPath = configPath,
            StatePath = statePath,
            AutoSaveDelay = TimeSpan.FromMilliseconds(50),
        });
        await service.InitializeAsync(autoStart: false);

        IReadOnlyList<SignalState> signals = service.GetSignals();
        Assert.Equal(count, signals.Count);
        SimulatorStatus status = service.GetStatus();
        Assert.Equal(count, status.TotalSignalCount);
        Assert.Equal(count, status.ActiveSignalCount);

        int digitalCount = config.Signals.Count(s => s.Kind == SignalKind.Digital);
        int analogCount = config.Signals.Count(s => s.Kind == SignalKind.Analog);
        Assert.Equal(digitalCount, status.DigitalCount);
        Assert.Equal(analogCount, status.AnalogCount);
        Assert.Equal(count, service.GetSignals().Select(s => s.Definition.SignalId).Distinct().Count());
        Assert.Equal(
            count,
            service.GetSignals().Select(s => (s.Definition.CommonAddress, s.Definition.Ioa)).Distinct().Count());

        // Change the first, middle and last signal; every other signal must keep its value.
        SignalState first = signals[0];
        SignalState middle = signals[count / 2];
        SignalState last = signals[count - 1];
        var before = signals.ToDictionary(s => s.Definition.SignalId, s => s.Value.ToDisplayString());

        ApplyNext(service, first);
        ApplyNext(service, middle);
        ApplyNext(service, last);

        foreach (SignalState state in service.GetSignals())
        {
            bool changed = state.Definition.SignalId == first.Definition.SignalId
                           || state.Definition.SignalId == middle.Definition.SignalId
                           || state.Definition.SignalId == last.Definition.SignalId;
            if (!changed)
                Assert.Equal(before[state.Definition.SignalId], state.Value.ToDisplayString());
            else
                Assert.NotEqual(before[state.Definition.SignalId], state.Value.ToDisplayString());
        }
    }

    [Fact]
    public async Task Config_With300SignalsAndCustomLargeRanges_LoadsWithoutArtificialMaximum()
    {
        using var temp = new TempDir("count-300");
        string configPath = temp.Combine("config", "simulator.config.json");
        string statePath = temp.Combine("state", "simulator.state.json");

        // Custom ranges far outside the defaults prove that ranges are not hard-coded and that 300 signals are fine.
        var ranges = new SimulatorAddressRanges(
            new SignalAddressRange(7, 100_000, 100_999),
            new SignalAddressRange(7, 500_000, 500_999));
        var signals = new List<SimulatorSignalDefinition>();
        for (int i = 0; i < 150; i++)
            signals.Add(ConfigFactory.Digital(100_000 + i, $"RTU-007.D{i:D3}", commonAddress: 7));
        for (int i = 0; i < 150; i++)
            signals.Add(ConfigFactory.Analog(500_000 + i, $"RTU-007.A{i:D3}", commonAddress: 7));

        await new SimulatorConfigStore().SaveAsync(configPath, ConfigFactory.Config(signals, ranges: ranges));

        await using var service = new SimulatorApplicationService(new SimulatorServiceOptions
        {
            ConfigPath = configPath,
            StatePath = statePath,
            AutoSaveDelay = TimeSpan.FromMilliseconds(50),
        });
        await service.InitializeAsync(autoStart: false);

        Assert.Equal(300, service.GetSignals().Count);
        Assert.Equal(150, service.GetStatus().DigitalCount);
        Assert.Equal(150, service.GetStatus().AnalogCount);

        service.ApplyDigital("RTU-007.D149", true);
        service.ApplyAnalogText("RTU-007.A149", "123.45");
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-007.D149").Value.Digital);
        Assert.Equal(123.45, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-007.A149").Value.Analog, 6);
    }

    [Fact]
    public void SourceCode_HasNoArtificialMaximumSignalsLimit()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        IEnumerable<MemberInfo> members = typeof(SimulatorConfigValidator).Assembly
            .GetTypes()
            .SelectMany(t => t.GetMembers(flags))
            .Where(m => m.Name.Contains("MaximumSignals", StringComparison.OrdinalIgnoreCase)
                        || m.Name.Contains("MaxSignals", StringComparison.OrdinalIgnoreCase));

        Assert.Empty(members);
    }

    private static SimulatorConfig BuildMixedConfig(int count)
    {
        var signals = new List<SimulatorSignalDefinition>(count);
        int digital = 0;
        int analog = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                digital++;
                signals.Add(ConfigFactory.Digital(1000 + digital, $"RTU-001.SIG.{digital:D4}.DIGITAL"));
            }
            else
            {
                analog++;
                signals.Add(ConfigFactory.Analog(2000 + analog, $"RTU-001.SIG.{analog:D4}.ANALOG", initialValue: analog));
            }
        }

        return ConfigFactory.Config(signals);
    }

    private static void ApplyNext(SimulatorApplicationService service, SignalState state)
    {
        if (state.Definition.Kind == SignalKind.Digital)
        {
            service.ApplyDigital(state.Definition.SignalId, !state.Value.Digital);
        }
        else
        {
            double next = Math.Min(state.Definition.MaxValue ?? 1000d, state.Value.Analog + 1d);
            service.ApplyAnalog(state.Definition.SignalId, next);
        }
    }
}
