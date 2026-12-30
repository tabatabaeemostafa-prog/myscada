using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Scada.Core;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;

namespace Scada.Simulator.Gui.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"scada-simgui-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch (Exception)
        {
            // Best-effort cleanup of a temp test directory.
        }
    }
}

internal static class TestConfig
{
    public static SimulatorSignalDefinition Digital(
        int ioa,
        string? signalId = null,
        bool initialValue = false,
        bool enabled = true)
        => new(
            signalId ?? $"RTU-001.DIGITAL.{ioa}",
            $"Digital {ioa}",
            SignalKind.Digital,
            1,
            ioa,
            PointCatalog.DigitalTypeId,
            SignalValue.FromDigital(initialValue),
            null,
            null,
            0,
            SignalQualitySelection.Good,
            enabled);

    public static SimulatorSignalDefinition Analog(
        int ioa,
        string? signalId = null,
        double initialValue = 0d,
        double min = 0d,
        double max = 1000d,
        int decimals = 2)
        => new(
            signalId ?? $"RTU-001.ANALOG.{ioa}",
            $"Analog {ioa}",
            SignalKind.Analog,
            1,
            ioa,
            PointCatalog.AnalogTypeId,
            SignalValue.FromAnalog(initialValue),
            min,
            max,
            decimals,
            SignalQualitySelection.Good,
            true);

    public static SimulatorConfig Config(IEnumerable<SimulatorSignalDefinition> signals, int tcpPort)
        => new(
            SimulatorConfig.CurrentSchemaVersion,
            "GUI-Test-Simulator",
            "127.0.0.1",
            tcpPort,
            SimulatorAddressRanges.Default,
            SimulatorScenarioOptions.Default,
            signals.ToList());

    public static SimulatorConfig TwoSignals(int port)
        => Config(
            [
                Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS", initialValue: false),
                Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5, min: 0, max: 1000, decimals: 2),
            ],
            port);

    public static SimulatorConfig ManySignals(int count, int port)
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

        return Config(signals, port);
    }
}

internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string because)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
                return;
            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Timed out after {timeout.TotalMilliseconds:F0}ms waiting until: {because}");

            await Task.Delay(15).ConfigureAwait(false);
        }
    }

    public static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>Disposable temp workspace holding a config/state path and one application service.</summary>
internal sealed class GuiEnv : IAsyncDisposable
{
    public GuiEnv(string prefix, SimulatorConfig? config, int? port = null)
    {
        Temp = new TempDir(prefix);
        ConfigPath = Temp.Combine("config", "simulator.config.json");
        StatePath = Temp.Combine("state", "simulator.state.json");
        Port = port ?? (config?.TcpPort ?? TestWait.GetFreePort());
        if (config is not null)
            new SimulatorConfigStore().SaveAsync(ConfigPath, config).GetAwaiter().GetResult();
    }

    public TempDir Temp { get; }

    public string ConfigPath { get; }

    public string StatePath { get; }

    public int Port { get; }

    public Task WriteConfigAsync(SimulatorConfig config)
        => new SimulatorConfigStore().SaveAsync(ConfigPath, config);

    public async Task WriteRawConfigAsync(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        await File.WriteAllTextAsync(ConfigPath, json);
        // Drop any older valid backup so the invalid main file cannot silently recover from it.
        string backup = AtomicJsonFileStore.BackupPath(ConfigPath);
        if (File.Exists(backup))
            File.Delete(backup);
    }

    public static string DuplicateAddressConfigJson(int tcpPort)
        => $$"""
{
  "schemaVersion": 1,
  "simulatorName": "GUI-Test-Simulator",
  "bindAddress": "127.0.0.1",
  "tcpPort": {{tcpPort}},
  "addressRanges": {
    "digital": { "commonAddress": 1, "startIoa": 1001, "endIoa": 1999 },
    "analog": { "commonAddress": 1, "startIoa": 2001, "endIoa": 2999 }
  },
  "scenario": { "enabled": false, "intervalMs": 1000 },
  "signals": [
    { "signalId": "RTU-001.FIRST", "displayName": "First", "kind": "digital", "commonAddress": 1, "ioa": 1001, "typeId": 30, "initialValue": false, "quality": "Good", "enabled": true },
    { "signalId": "RTU-001.SECOND", "displayName": "Second", "kind": "digital", "commonAddress": 1, "ioa": 1001, "typeId": 30, "initialValue": false, "quality": "Good", "enabled": true }
  ]
}
""";

    public ValueTask DisposeAsync()
    {
        Temp.Dispose();
        return ValueTask.CompletedTask;
    }
}
