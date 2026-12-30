using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Scada.Core;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;
using Scada.Simulator.Tests.Support;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Tests;

public class ApplicationServiceTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    private sealed class TestEnv : IAsyncDisposable
    {
        public TestEnv(string prefix)
        {
            Temp = new TempDir(prefix);
            ConfigPath = Temp.Combine("config", "simulator.config.json");
            StatePath = Temp.Combine("state", "simulator.state.json");
        }

        public TempDir Temp { get; }

        public string ConfigPath { get; }

        public string StatePath { get; }

        public async Task WriteConfigAsync(SimulatorConfig config)
            => await new SimulatorConfigStore().SaveAsync(ConfigPath, config);

        /// <summary>Writes raw config text, bypassing validation, to simulate an externally corrupted/invalid file.</summary>
        public async Task WriteRawConfigAsync(string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            await File.WriteAllTextAsync(ConfigPath, json);
            // Drop any older valid backup so the invalid main file cannot silently recover from it.
            string backup = AtomicJsonFileStore.BackupPath(ConfigPath);
            if (File.Exists(backup))
                File.Delete(backup);
        }

        public static string InvalidDuplicateAddressConfigJson(int tcpPort = 2404)
            => $$"""
{
  "schemaVersion": 1,
  "simulatorName": "Test-Simulator",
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

        public SimulatorApplicationService CreateService(
            TimeSpan? autoSaveDelay = null,
            SimulatorStateStore? stateStore = null,
            int eventLogCapacity = 200,
            IPhase0Log? log = null,
            bool createDefaultConfigIfMissing = true)
            => new(
                new SimulatorServiceOptions
                {
                    ConfigPath = ConfigPath,
                    StatePath = StatePath,
                    AutoSaveDelay = autoSaveDelay ?? TimeSpan.FromSeconds(5),
                    EventLogCapacity = eventLogCapacity,
                    CreateDefaultConfigIfMissing = createDefaultConfigIfMissing,
                },
                log,
                stateStore: stateStore);

        public async ValueTask DisposeAsync()
        {
            await Task.CompletedTask;
            Temp.Dispose();
        }
    }

    private static SimulatorConfig DefaultMixedConfig(int port = 2404)
        => ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.BREAKER", initialValue: false),
                ConfigFactory.Analog(2001, "RTU-001.CURRENT", initialValue: 0d, min: 0d, max: 1000d, decimals: 2),
            ],
            tcpPort: port);

    [Fact]
    public void DefaultOptions_UsePathsRelativeToWorkingDirectory_AndBoundedDebounce()
    {
        var options = new SimulatorServiceOptions();

        Assert.Equal("config/simulator.config.json", options.ConfigPath);
        Assert.Equal("state/simulator.state.json", options.StatePath);
        Assert.False(Path.IsPathRooted(options.ConfigPath));
        Assert.False(Path.IsPathRooted(options.StatePath));
        Assert.Equal(TimeSpan.FromMilliseconds(500), options.AutoSaveDelay);
        Assert.Equal(200, options.EventLogCapacity);
    }

    [Fact]
    public async Task AutoSave_DebouncesBurstChanges_WritesOnlyLatestStateOnce()
    {
        await using var env = new TestEnv("autosave-debounce");
        await env.WriteConfigAsync(DefaultMixedConfig());
        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromMilliseconds(250));
        await service.InitializeAsync(autoStart: false);

        // A burst of edits faster than the debounce window must not write the file for every change.
        service.ApplyDigital("RTU-001.BREAKER", true);
        service.ApplyDigital("RTU-001.BREAKER", false);
        service.ApplyDigital("RTU-001.BREAKER", true);
        service.ApplyAnalogText("RTU-001.CURRENT", "12.5");

        Assert.Equal(0, service.SaveCount);
        Assert.True(service.HasPendingChanges);
        Assert.False(File.Exists(env.StatePath));

        await Wait.UntilAsync(() => service.SaveCount == 1, WaitTimeout, "debounced auto-save did not run");
        await Task.Delay(450);

        Assert.Equal(1, service.SaveCount);
        Assert.False(service.HasPendingChanges);
        StateLoadResult loaded = await new SimulatorStateStore().LoadAsync(env.StatePath);
        Assert.NotNull(loaded.State);
        Assert.True(loaded.State!.Signals.Single(s => s.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(12.5, loaded.State.Signals.Single(s => s.SignalId == "RTU-001.CURRENT").Value.Analog, 6);

        // Flushing an already-saved state must be a no-op.
        await service.FlushPendingSaveAsync();
        Assert.Equal(1, service.SaveCount);
        Assert.NotNull(service.GetStatus().LastSaveAt);
    }

    [Fact]
    public async Task ExplicitSave_WritesImmediately_RegardlessOfDebounceWindow()
    {
        await using var env = new TestEnv("explicit-save");
        await env.WriteConfigAsync(DefaultMixedConfig());
        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30));
        await service.InitializeAsync(autoStart: false);

        service.ApplyDigital("RTU-001.BREAKER", true);
        Assert.True(service.HasPendingChanges);
        Assert.Equal(0, service.SaveCount);

        await service.SaveStateAsync();

        Assert.Equal(1, service.SaveCount);
        Assert.False(service.HasPendingChanges);
        Assert.True(File.Exists(env.StatePath));
        Assert.Contains(service.GetLogEntries(), e => e.Message.Contains("State saved", StringComparison.Ordinal));

        // Explicit Save always writes, even when nothing changed.
        await service.SaveStateAsync();
        Assert.Equal(2, service.SaveCount);

        StateLoadResult loaded = await new SimulatorStateStore().LoadAsync(env.StatePath);
        Assert.True(Assert.Single(loaded.State!.Signals, s => s.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.NotNull(loaded.State.LastSaveTimestamp);

        await service.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_FlushesPendingChange_SoRestartKeepsLastValue()
    {
        await using var env = new TestEnv("dispose-flush");
        await env.WriteConfigAsync(DefaultMixedConfig());
        var service = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30));
        await service.InitializeAsync(autoStart: false);

        service.ApplyDigital("RTU-001.BREAKER", true);
        Assert.False(File.Exists(env.StatePath));
        await service.DisposeAsync();

        Assert.Equal(1, service.SaveCount);
        StateLoadResult loaded = await new SimulatorStateStore().LoadAsync(env.StatePath);
        Assert.True(Assert.Single(loaded.State!.Signals, s => s.SignalId == "RTU-001.BREAKER").Value.Digital);
    }

    [Fact]
    public async Task AutoSave_StorageFailure_IsRecordedInLastErrorAndLog_AndDoesNotCrashOrLoseMemoryState()
    {
        await using var env = new TestEnv("autosave-error");
        await env.WriteConfigAsync(DefaultMixedConfig());
        var failingStore = new SimulatorStateStore(
            new AtomicJsonFileStore(_ => throw new IOException("There is not enough space on the disk (simulated).")));
        var log = new RecordingLog();
        await using var service = env.CreateService(
            autoSaveDelay: TimeSpan.FromMilliseconds(40),
            stateStore: failingStore,
            log: log);
        await service.InitializeAsync(autoStart: false);

        service.ApplyDigital("RTU-001.BREAKER", true);
        service.ApplyAnalogText("RTU-001.CURRENT", "7.25");

        await Wait.UntilAsync(
            () => service.GetStatus().LastError?.Contains("not enough space", StringComparison.OrdinalIgnoreCase) == true,
            WaitTimeout,
            "auto-save storage failure was not surfaced in LastError");

        SimulatorStatus status = service.GetStatus();
        Assert.False(status.IsRunning);
        Assert.Contains(env.StatePath, status.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(env.StatePath));
        Assert.Contains(service.GetLogEntries(), e => e.Level == "Error" && e.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase));
        Assert.True(log.HasEvent("state_save_failed"));

        // The in-memory value is kept and the service remains usable after the storage failure.
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(7.25, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
        service.ApplyDigital("RTU-001.BREAKER", false);
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);

        // Explicit Save also throws StorageException to the caller (the GUI catches and displays it).
        service.ClearError();
        Assert.Null(service.GetStatus().LastError);
        StorageException ex = await Assert.ThrowsAsync<StorageException>(() => service.SaveStateAsync());
        Assert.Contains("not enough space", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not enough space", service.GetStatus().LastError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Apply_ValidationFailures_DoNotMutateStateOrRaiseEvents()
    {
        await using var env = new TestEnv("apply-validation");
        await env.WriteConfigAsync(ConfigFactory.Config(
        [
            ConfigFactory.Digital(1001, "RTU-001.BREAKER", initialValue: false),
            ConfigFactory.Analog(2001, "RTU-001.CURRENT", initialValue: 1.5, min: 0, max: 100, decimals: 2),
        ]));
        await using var service = env.CreateService();
        await service.InitializeAsync(autoStart: false);

        int signalChanged = 0;
        service.SignalChanged += _ => Interlocked.Increment(ref signalChanged);

        Assert.Throws<SignalValidationException>(() => service.ApplyAnalogText("RTU-001.CURRENT", "NaN"));
        Assert.Throws<SignalValidationException>(() => service.ApplyAnalogText("RTU-001.CURRENT", "Infinity"));
        Assert.Throws<SignalValidationException>(() => service.ApplyAnalogText("RTU-001.CURRENT", "not-a-number"));
        Assert.Throws<SignalValidationException>(() => service.ApplyAnalogText("RTU-001.CURRENT", "100.01"));
        Assert.Throws<SignalValidationException>(() => service.ApplyAnalogText("RTU-001.CURRENT", "-0.01"));
        Assert.Throws<SignalValidationException>(() => service.ApplyDigital("RTU-001.BREAKER", true, "BogusQuality"));
        Assert.Throws<SignalValidationException>(() => service.Apply("RTU-001.BREAKER", null, null, "Good"));
        Assert.Throws<SignalValidationException>(() => service.Apply("RTU-001.CURRENT", null, null, "Good"));
        Assert.Throws<SignalValidationException>(() => service.ApplyDigital("RTU-001.CURRENT", true));
        Assert.Throws<SignalNotFoundException>(() => service.ApplyDigital("RTU-001.DOES.NOT.EXIST", true));
        Assert.Throws<SignalValidationException>(() => service.ApplyQuality("RTU-001.BREAKER", " "));

        Assert.Equal(0, Volatile.Read(ref signalChanged));
        Assert.Equal(0, service.SaveCount);
        Assert.Equal(1.5, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Null(service.GetStatus().LastChange);
        Assert.Null(service.GetStatus().LastError);
    }

    [Fact]
    public async Task Apply_ValidChange_UpdatesSignalsStatusQualityAndEvents()
    {
        await using var env = new TestEnv("apply-valid");
        await env.WriteConfigAsync(DefaultMixedConfig());
        await using var service = env.CreateService();
        await service.InitializeAsync(autoStart: false);

        var changes = new ConcurrentQueue<SignalChange>();
        int signalsReplaced = 0;
        int statusChanged = 0;
        service.SignalChanged += changes.Enqueue;
        service.SignalsReplaced += () => Interlocked.Increment(ref signalsReplaced);
        service.StatusChanged += () => Interlocked.Increment(ref statusChanged);

        SignalChange digital = service.ApplyDigital("RTU-001.BREAKER", true, "CommunicationLost");
        SignalChange analog = service.ApplyAnalogText("RTU-001.CURRENT", " 12.345 ", "OutOfRange");
        SignalChange qualityOnly = service.ApplyQuality("RTU-001.BREAKER", "Good");

        Assert.Equal(SignalChangeCause.User, digital.Cause);
        Assert.Equal("CommunicationLost", digital.State.Quality.Name);
        Assert.Equal(SignalQuality.Invalid | SignalQuality.NotTopical, digital.State.Quality.Flags);
        Assert.Equal(ValueType.Digital, digital.State.Value.Type);
        Assert.Equal(SignalChangeCause.User, analog.Cause);
        Assert.Equal(12.35, analog.State.Value.Analog, 6);
        Assert.Equal("OutOfRange", analog.State.Quality.Name);
        Assert.Equal(SignalQuality.Overflow, analog.State.Quality.Flags);
        Assert.True(qualityOnly.State.Value.Digital);
        Assert.Equal("Good", qualityOnly.State.Quality.Name);
        Assert.Equal(0, signalsReplaced);

        SignalChange[] captured = changes.ToArray();
        Assert.Equal(3, captured.Length);
        Assert.Contains("RTU-001.BREAKER", service.GetStatus().LastChange);
        Assert.Contains("Good", service.GetStatus().LastChange);
        Assert.NotNull(service.GetStatus().LastChangeAt);
        Assert.True(Volatile.Read(ref statusChanged) >= 3);

        Assert.Equal(1, service.GetStatus().DigitalCount);
        Assert.Equal(1, service.GetStatus().AnalogCount);
        Assert.Equal(2, service.GetStatus().TotalSignalCount);
        Assert.Equal(2, service.GetStatus().ActiveSignalCount);

        // Change log keeps newest entries and is bounded in memory only.
        IReadOnlyList<SimulatorLogEntry> entries = service.GetLogEntries();
        Assert.Contains(entries, e => e.SignalId == "RTU-001.BREAKER" && e.Message.Contains("CommunicationLost", StringComparison.Ordinal));
        Assert.Contains(entries, e => e.SignalId == "RTU-001.CURRENT" && e.Message.Contains("12.35", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SignalChangedSubscriberThrowing_DoesNotBreakApply()
    {
        await using var env = new TestEnv("subscriber-failure");
        await env.WriteConfigAsync(DefaultMixedConfig());
        var log = new RecordingLog();
        await using var service = env.CreateService(log: log);
        await service.InitializeAsync(autoStart: false);

        service.SignalChanged += _ => throw new InvalidOperationException("subscriber exploded");
        int laterSubscriberCalls = 0;
        service.SignalChanged += _ => Interlocked.Increment(ref laterSubscriberCalls);

        SignalChange change = service.ApplyDigital("RTU-001.BREAKER", true);

        Assert.True(change.State.Value.Digital);
        Assert.Equal(1, Volatile.Read(ref laterSubscriberCalls));
        Assert.True(log.HasEvent("event_handler_failed"));
        Assert.Equal(SignalChangeCause.User, change.Cause);
    }

    [Fact]
    public async Task Reset_RestoresPersistedStateElseInitialValue_AndRejectsDisabledSignals()
    {
        await using var env = new TestEnv("reset");
        SimulatorSignalDefinition digital = ConfigFactory.Digital(1001, "RTU-001.BREAKER", initialValue: false);
        SimulatorSignalDefinition analog = ConfigFactory.Analog(2001, "RTU-001.CURRENT", initialValue: 0d, min: 0, max: 1000, decimals: 2);
        SimulatorSignalDefinition disabled = ConfigFactory.Digital(1002, "RTU-001.DISABLED", enabled: false);
        await env.WriteConfigAsync(ConfigFactory.Config([digital, analog, disabled]));

        var stateStore = new SimulatorStateStore();
        await stateStore.SaveAsync(
            env.StatePath,
            new PersistedSimulatorState(
                1,
                DateTimeOffset.UtcNow,
                [
                    // Persisted digital state is valid and must win over the definition's initial value.
                    new PersistedSignalState("RTU-001.BREAKER", SignalValue.FromDigital(true), "Bad", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                    // Persisted analog value is outside the current max and must be ignored in favour of the initial value.
                    new PersistedSignalState("RTU-001.CURRENT", SignalValue.FromAnalog(5000d), "Good", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                ]));

        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30));
        await service.InitializeAsync(autoStart: false);

        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(0d, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
        Assert.Contains("RTU-001.CURRENT", service.GetStatus().LastError);

        service.ApplyDigital("RTU-001.BREAKER", false);
        service.ApplyAnalog("RTU-001.CURRENT", 42d);

        SignalChange digitalReset = await service.ResetSignalAsync("RTU-001.BREAKER");
        Assert.Equal(SignalChangeCause.Reset, digitalReset.Cause);
        Assert.True(digitalReset.State.Value.Digital);
        Assert.Equal("Bad", digitalReset.State.Quality.Name);
        Assert.False(digitalReset.PreviousValue.Digital);

        // Persisted analog value was invalid for the current config -> reset falls back to the configured initial value.
        SignalChange analogReset = await service.ResetSignalAsync("RTU-001.CURRENT");
        Assert.Equal(SignalChangeCause.Reset, analogReset.Cause);
        Assert.Equal(0d, analogReset.State.Value.Analog, 6);
        Assert.Equal("Good", analogReset.State.Quality.Name);

        Assert.Throws<SignalValidationException>(() => service.ApplyDigital("RTU-001.DISABLED", true));
        await Assert.ThrowsAsync<SignalValidationException>(() => service.ResetSignalAsync("RTU-001.DISABLED"));
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.DISABLED").Value.Digital);
    }

    [Fact]
    public async Task Reset_WithoutAnyStateFile_UsesInitialValue()
    {
        await using var env = new TestEnv("reset-initial");
        await env.WriteConfigAsync(DefaultMixedConfig());
        await using var service = env.CreateService();
        await service.InitializeAsync(autoStart: false);

        service.ApplyAnalogText("RTU-001.CURRENT", "77.7");
        Assert.Equal(77.7, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);

        SignalChange reset = await service.ResetSignalAsync("RTU-001.CURRENT");

        Assert.Equal(SignalChangeCause.Reset, reset.Cause);
        Assert.Equal(0d, reset.State.Value.Analog, 6);
        Assert.Equal("Good", reset.State.Quality.Name);
    }

    [Fact]
    public async Task Reload_ValidConfig_RebuildsRuntime_RestartsServerOnNewPort_AndRestoresState()
    {
        await using var env = new TestEnv("reload-valid");
        int port1 = Wait.GetFreePort();
        int port2 = Wait.GetFreePort();
        await env.WriteConfigAsync(DefaultMixedConfig(port1));

        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30));
        await service.InitializeAsync(autoStart: true);
        Assert.True(service.GetStatus().IsRunning);
        service.ApplyDigital("RTU-001.BREAKER", true, "Substituted");
        await service.SaveStateAsync();

        int replaced = 0;
        service.SignalsReplaced += () => Interlocked.Increment(ref replaced);

        SimulatorConfig reloaded = ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.BREAKER", initialValue: false),
                ConfigFactory.Analog(2001, "RTU-001.CURRENT", initialValue: 0d, min: 0, max: 1000, decimals: 2),
                ConfigFactory.Digital(1002, "RTU-001.EXTRA", initialValue: false),
            ],
            tcpPort: port2,
            name: "Reloaded-Simulator");
        await env.WriteConfigAsync(reloaded);

        bool running = await service.ReloadAsync();

        Assert.True(running);
        Assert.Equal(1, Volatile.Read(ref replaced));
        SimulatorStatus status = service.GetStatus();
        Assert.True(status.IsRunning);
        Assert.Equal("Reloaded-Simulator", status.SimulatorName);
        Assert.Equal(port2, status.TcpPort);
        Assert.Equal(3, status.TotalSignalCount);
        Assert.Equal(2, status.DigitalCount);
        Assert.Equal(1, status.AnalogCount);
        Assert.Null(status.LastError);

        // Existing signal restored from persisted state; the new signal gets its initial value.
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal("Substituted", service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Quality.Name);
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.EXTRA").Value.Digital);

        // The server listens on the new port and the old port is closed.
        await Wait.UntilAsync(
            () => CanConnect(port2),
            WaitTimeout,
            $"reloaded station is not listening on new port {port2}");
        Assert.False(CanConnect(port1));
        Assert.Contains(service.GetLogEntries(), e => e.Message.Contains("Configuration reloaded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reload_InvalidConfig_LeavesRuntimeUntouched_AndRecordsError()
    {
        await using var env = new TestEnv("reload-invalid");
        int port = Wait.GetFreePort();
        await env.WriteConfigAsync(DefaultMixedConfig(port));
        var log = new RecordingLog();

        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30), log: log);
        await service.InitializeAsync(autoStart: true);
        service.ApplyDigital("RTU-001.BREAKER", true);
        await service.SaveStateAsync();

        int replaced = 0;
        service.SignalsReplaced += () => Interlocked.Increment(ref replaced);

        // Invalid config: duplicate (CA, IOA) addresses.
        await env.WriteRawConfigAsync(TestEnv.InvalidDuplicateAddressConfigJson(port));

        SimulatorConfigurationException ex = await Assert.ThrowsAsync<SimulatorConfigurationException>(() => service.ReloadAsync());

        Assert.Contains("duplicate (CA, IOA)", ex.Message);
        Assert.Equal(0, Volatile.Read(ref replaced));
        SimulatorStatus status = service.GetStatus();
        Assert.True(status.IsRunning);
        Assert.Equal(port, status.TcpPort);
        Assert.Equal(2, status.TotalSignalCount);
        Assert.Contains("duplicate (CA, IOA)", status.LastError!);
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.True(CanConnect(port));

        // Also broken JSON must not touch the runtime.
        await File.WriteAllTextAsync(env.ConfigPath, "{ not valid json");
        await Assert.ThrowsAsync<SimulatorConfigurationException>(() => service.ReloadAsync());
        Assert.True(service.GetStatus().IsRunning);
        Assert.Equal(2, service.GetStatus().TotalSignalCount);
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Contains(service.GetLogEntries(), e => e.Level == "Error" && e.Message.Contains("invalid", StringComparison.OrdinalIgnoreCase));
        Assert.True(log.HasEvent("reload_failed"));
    }

    [Fact]
    public async Task Restart_RestoresLastValidStateValuesQualitiesAndTimestamps()
    {
        await using var env = new TestEnv("restart");
        await env.WriteConfigAsync(DefaultMixedConfig());

        DateTimeOffset expectedSource;
        DateTimeOffset expectedChanged;
        DateTimeOffset expectedUpdated;
        var log1 = new RecordingLog();
        await using (var first = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30), log: log1))
        {
            await first.InitializeAsync(autoStart: false);
            first.ApplyDigital("RTU-001.BREAKER", true, "CommunicationLost");
            first.ApplyAnalogText("RTU-001.CURRENT", "123.45", "OutOfRange");
            await first.SaveStateAsync();
            SignalState state = first.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT");
            expectedSource = state.SourceTimestamp;
            expectedChanged = state.LastChangedAt;
            expectedUpdated = state.LastUpdatedAt;
        }

        var log2 = new RecordingLog();
        await using var second = env.CreateService(log: log2);
        bool started = await second.InitializeAsync(autoStart: false);

        Assert.False(started);
        Assert.Null(second.GetStatus().LastError);
        SignalState digital = second.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER");
        SignalState analog = second.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT");
        Assert.True(digital.Value.Digital);
        Assert.Equal("CommunicationLost", digital.Quality.Name);
        Assert.Equal(123.45, analog.Value.Analog, 6);
        Assert.Equal("OutOfRange", analog.Quality.Name);
        Assert.Equal(expectedSource, analog.SourceTimestamp);
        Assert.Equal(expectedChanged, analog.LastChangedAt);
        Assert.Equal(expectedUpdated, analog.LastUpdatedAt);
        Assert.False(second.HasPendingChanges);
        Assert.True(log2.HasEvent("simulator_initialized"));
    }

    [Fact]
    public async Task Initialize_CorruptStateFile_UsesInitialValues_RecordsWarning_AndDoesNotTouchConfig()
    {
        await using var env = new TestEnv("corrupt-state");
        await env.WriteConfigAsync(DefaultMixedConfig());
        byte[] configBefore = await File.ReadAllBytesAsync(env.ConfigPath);
        Directory.CreateDirectory(Path.GetDirectoryName(env.StatePath)!);
        await File.WriteAllTextAsync(env.StatePath, "{ this is not valid state");
        await File.WriteAllTextAsync(env.StatePath + ".bak", "also corrupt");

        var log = new RecordingLog();
        await using var service = env.CreateService(log: log);

        bool started = await service.InitializeAsync(autoStart: false);

        Assert.False(started);
        Assert.Equal(configBefore, await File.ReadAllBytesAsync(env.ConfigPath));
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(0d, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
        Assert.False(string.IsNullOrWhiteSpace(service.GetStatus().LastError));
        Assert.Contains("invalid", service.GetStatus().LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(service.GetLogEntries(), e => e.Level == "Warning" && e.Message.Contains("invalid", StringComparison.OrdinalIgnoreCase));

        // The simulator keeps working and a save repairs the state file with the new schema-valid latest state.
        service.ApplyDigital("RTU-001.BREAKER", true);
        await service.SaveStateAsync();
        StateLoadResult repaired = await new SimulatorStateStore().LoadAsync(env.StatePath);
        Assert.NotNull(repaired.State);
        Assert.True(Assert.Single(repaired.State!.Signals, s => s.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(configBefore, await File.ReadAllBytesAsync(env.ConfigPath));
    }

    [Fact]
    public async Task Initialize_MissingConfig_WithDefaultCreation_CreatesOnceAndNeverOverwritesExisting()
    {
        await using var env = new TestEnv("default-config");
        Assert.False(File.Exists(env.ConfigPath));

        var log = new RecordingLog();
        await using (var first = env.CreateService(log: log))
        {
            await first.InitializeAsync(autoStart: false);

            Assert.True(File.Exists(env.ConfigPath));
            SimulatorConfig? created = first.GetConfig();
            Assert.NotNull(created);
            Assert.Equal(2, created!.Signals.Count);
            Assert.Contains(created.Signals, s => s.Kind == SignalKind.Digital && s.TypeId == 30 && s.CommonAddress == 1 && s.Ioa == 1001);
            Assert.Contains(created.Signals, s => s.Kind == SignalKind.Analog && s.TypeId == 36 && s.CommonAddress == 1 && s.Ioa == 2001);
            Assert.True(log.HasEvent("config_created"));
            Assert.Null(first.GetStatus().LastError);
        }

        // Replace the file with a custom configuration and start a new service: it must be loaded, not overwritten.
        SimulatorConfig custom = ConfigFactory.Config([ConfigFactory.Digital(1500, "RTU-001.CUSTOM")]);
        await env.WriteConfigAsync(custom);
        byte[] customBytes = await File.ReadAllBytesAsync(env.ConfigPath);

        await using var second = env.CreateService();
        await second.InitializeAsync(autoStart: false);

        SimulatorConfig? loadedCustom = second.GetConfig();
        Assert.NotNull(loadedCustom);
        Assert.Equal(custom.TcpPort, loadedCustom!.TcpPort);
        Assert.Equal(custom.SimulatorName, loadedCustom.SimulatorName);
        Assert.Equal(custom.Signals, loadedCustom.Signals);
        Assert.Equal(customBytes, await File.ReadAllBytesAsync(env.ConfigPath));
        Assert.Single(second.GetSignals());
        Assert.Equal("RTU-001.CUSTOM", second.GetSignals()[0].Definition.SignalId);
    }

    [Fact]
    public async Task Initialize_MissingConfig_WhenCreationDisabled_ThrowsAndRecordsError()
    {
        await using var env = new TestEnv("missing-config");
        await using var service = env.CreateService(createDefaultConfigIfMissing: false);

        SimulatorConfigurationException ex = await Assert.ThrowsAsync<SimulatorConfigurationException>(() =>
            service.InitializeAsync(autoStart: false));

        Assert.Contains("was not found", ex.Message);
        Assert.False(service.IsInitialized);
        Assert.False(File.Exists(env.ConfigPath));
        Assert.Contains("was not found", service.GetStatus().LastError!);
    }

    [Fact]
    public async Task Initialize_InvalidConfig_ThrowsAndRecordsErrorWithoutCreatingState()
    {
        await using var env = new TestEnv("invalid-config");
        await env.WriteRawConfigAsync(TestEnv.InvalidDuplicateAddressConfigJson());
        await using var service = env.CreateService();

        SimulatorConfigurationException ex = await Assert.ThrowsAsync<SimulatorConfigurationException>(() =>
            service.InitializeAsync(autoStart: false));

        Assert.Contains("duplicate (CA, IOA)", ex.Message);
        Assert.False(service.IsInitialized);
        Assert.False(File.Exists(env.StatePath));
        Assert.Contains("duplicate (CA, IOA)", service.GetStatus().LastError!);
    }

    [Fact]
    public async Task Scenario_ChangesValuesOnlyWhileServerIsRunning()
    {
        await using var env = new TestEnv("scenario");
        int port = Wait.GetFreePort();
        await env.WriteConfigAsync(ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.BREAKER", initialValue: false),
                ConfigFactory.Analog(2001, "RTU-001.CURRENT", initialValue: 0d, min: 0d, max: 3d, decimals: 2),
            ],
            tcpPort: port,
            scenario: new SimulatorScenarioOptions(Enabled: true, IntervalMs: 60)));

        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromMilliseconds(80));
        await service.InitializeAsync(autoStart: false);

        var causes = new ConcurrentQueue<SignalChangeCause>();
        service.SignalChanged += change => causes.Enqueue(change.Cause);

        await Task.Delay(250);
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(0d, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
        Assert.DoesNotContain(SignalChangeCause.Scenario, causes);

        Assert.True(await service.StartServerAsync());
        await Wait.UntilAsync(
            () => service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital,
            WaitTimeout,
            "scenario did not toggle the digital signal after server start");

        Assert.Contains(SignalChangeCause.Scenario, causes);

        // Analog steps +1 each tick and wraps to min after max.
        var seen = new HashSet<double>();
        await Wait.UntilAsync(
            () =>
            {
                seen.Add(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog);
                return seen.Contains(1d) && seen.Contains(2d) && seen.Contains(3d);
            },
            WaitTimeout,
            "scenario did not step the analog value through 1, 2, 3");

        await Wait.UntilAsync(() => service.SaveCount >= 1, WaitTimeout, "scenario changes were not auto-saved");
        await service.StopServerAsync();
        Assert.False(service.GetStatus().IsRunning);

        string digitalAfterStop = service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.ToDisplayString();
        double analogAfterStop = service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog;
        int changesAtStop = causes.Count;

        await Task.Delay(300);
        Assert.Equal(digitalAfterStop, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.ToDisplayString());
        Assert.Equal(analogAfterStop, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
        Assert.Equal(changesAtStop, causes.Count);

        // Changes made by the scenario keep the configured quality and are marked as Scenario cause.
        Assert.All(causes, cause => Assert.Equal(SignalChangeCause.Scenario, cause));
    }

    [Fact]
    public async Task PortConflict_StartFailure_IsRecorded_AndServerCanStartAfterPortIsFreed()
    {
        await using var env = new TestEnv("port-conflict");
        int port = Wait.GetFreePort();
        await env.WriteConfigAsync(DefaultMixedConfig(port));
        var log = new RecordingLog();

        var blocker = new TcpListener(IPAddress.Loopback, port);
        blocker.Start();
        try
        {
            await using var service = env.CreateService(log: log);
            bool started = await service.InitializeAsync(autoStart: true);

            Assert.False(started);
            SimulatorStatus status = service.GetStatus();
            Assert.False(status.IsRunning);
            Assert.Contains("Failed to start IEC 104 server", status.LastError!);
            Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), status.LastError!);
            Assert.True(log.HasEvent("server_start_failed"));
            Assert.Contains(service.GetLogEntries(), e => e.Level == "Error" && e.Message.Contains("Failed to start", StringComparison.Ordinal));

            blocker.Stop();
            blocker = null!;

            Assert.True(await service.StartServerAsync());
            await Wait.UntilAsync(() => CanConnect(port), WaitTimeout, $"server is not listening on port {port} after retry");
            Assert.True(service.GetStatus().IsRunning);
            Assert.Contains(service.GetLogEntries(), e => e.Message.Contains("IEC 104 server listening", StringComparison.Ordinal));

            await service.StopServerAsync();
            Assert.False(service.GetStatus().IsRunning);
            Assert.False(service.IsInitialized == false);
        }
        finally
        {
            blocker?.Stop();
        }
    }

    [Fact]
    public async Task ChangeLog_IsBoundedInMemory_AndNeverWrittenToStateFile()
    {
        await using var env = new TestEnv("bounded-log");
        await env.WriteConfigAsync(DefaultMixedConfig());
        await using var service = env.CreateService(eventLogCapacity: 6);
        await service.InitializeAsync(autoStart: false);

        for (int i = 0; i < 25; i++)
            service.ApplyDigital("RTU-001.BREAKER", i % 2 == 0);

        IReadOnlyList<SimulatorLogEntry> entries = service.GetLogEntries();
        Assert.Equal(6, entries.Count);
        Assert.Contains("Good", entries[^1].Message);
        Assert.True(entries[^1].Timestamp >= entries[0].Timestamp);

        await service.SaveStateAsync();
        string stateJson = await File.ReadAllTextAsync(env.StatePath);
        string configJson = await File.ReadAllTextAsync(env.ConfigPath);
        Assert.DoesNotContain("signal_changed", stateJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ChangeLog", stateJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("history", stateJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signal_changed", configJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Initialize_StateLoadFailure_IsKeptInLastError_AndRuntimeStartsFromInitialValues()
    {
        await using var env = new TestEnv("state-load-error");
        await env.WriteConfigAsync(DefaultMixedConfig());
        var log = new RecordingLog();
        var failingStateRead = new SimulatorStateStore(
            new AtomicJsonFileStore(null, path =>
            {
                if (path.EndsWith("simulator.state.json", StringComparison.Ordinal))
                    throw new IOException("state read denied (simulated).");
            }));

        await using var service = env.CreateService(stateStore: failingStateRead, log: log);
        await service.InitializeAsync(autoStart: false);

        SimulatorStatus status = service.GetStatus();
        Assert.True(status.IsInitialized);
        Assert.Contains("Failed to load state", status.LastError!);
        Assert.Contains("state read denied", status.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.True(log.HasEvent("state_load_failed"));
        Assert.False(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Equal(0d, service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.CURRENT").Value.Analog, 6);
    }

    [Fact]
    public async Task Reset_WhenStateReadFails_AbortsWithoutMutatingSignalOrOverwritingState()
    {
        await using var env = new TestEnv("reset-read-error");
        await env.WriteConfigAsync(DefaultMixedConfig());
        bool failReads = false;
        var stateStore = new SimulatorStateStore(
            new AtomicJsonFileStore(null, _ =>
            {
                if (failReads)
                    throw new IOException("state read denied (simulated).");
            }));

        await using var service = env.CreateService(autoSaveDelay: TimeSpan.FromSeconds(30), stateStore: stateStore);
        await service.InitializeAsync(autoStart: false);
        service.ApplyDigital("RTU-001.BREAKER", true);
        await service.SaveStateAsync();
        byte[] stateBefore = await File.ReadAllBytesAsync(env.StatePath);

        failReads = true;
        StorageException ex = await Assert.ThrowsAsync<StorageException>(() => service.ResetSignalAsync("RTU-001.BREAKER"));
        Assert.Contains("state read denied", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Initial value is false; the current/persisted value true must not be replaced after a read failure.
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == "RTU-001.BREAKER").Value.Digital);
        Assert.Contains("Failed to load state", service.GetStatus().LastError!);
        Assert.Equal(stateBefore, await File.ReadAllBytesAsync(env.StatePath));
    }

    [Fact]
    public async Task AutoSave_RetriesAreBounded_AndExplicitSaveResumesAutoSaveAfterRecovery()
    {
        await using var env = new TestEnv("autosave-bounded");
        await env.WriteConfigAsync(DefaultMixedConfig());
        bool failWrites = true;
        var stateStore = new SimulatorStateStore(
            new AtomicJsonFileStore(_ =>
            {
                if (failWrites)
                    throw new IOException("disk full (simulated).");
            }));
        var log = new RecordingLog();
        await using var service = env.CreateService(
            autoSaveDelay: TimeSpan.FromMilliseconds(30),
            stateStore: stateStore,
            log: log);
        await service.InitializeAsync(autoStart: false);

        service.ApplyDigital("RTU-001.BREAKER", true);
        await Wait.UntilAsync(
            () => service.GetLogEntries().Any(e => e.Message.Contains("Auto-save paused", StringComparison.Ordinal)),
            WaitTimeout,
            "auto-save was not suspended after consecutive storage failures");
        await Task.Delay(250);

        int failures = log.Entries.Count(e => e.EventName == "state_save_failed");
        Assert.InRange(failures, 1, 3);
        Assert.Equal(0, service.SaveCount);
        Assert.True(service.HasPendingChanges);
        Assert.Contains("disk full", service.GetStatus().LastError!, StringComparison.OrdinalIgnoreCase);

        // Another change while auto-save is suspended does not restart the retry loop.
        service.ApplyDigital("RTU-001.BREAKER", false);
        await Task.Delay(150);
        Assert.Equal(0, service.SaveCount);
        Assert.Equal(failures, log.Entries.Count(e => e.EventName == "state_save_failed"));

        // After the storage recovers, an explicit Save succeeds and re-enables auto-save.
        failWrites = false;
        await service.SaveStateAsync();
        Assert.Equal(1, service.SaveCount);
        Assert.False(service.HasPendingChanges);

        service.ApplyDigital("RTU-001.BREAKER", true);
        await Wait.UntilAsync(() => service.SaveCount == 2, WaitTimeout, "auto-save did not resume after a successful explicit save");
        Assert.False(service.HasPendingChanges);
    }

    [Fact]
    public async Task Initialize_SameConfigAndStatePath_IsRejected()
    {
        await using var env = new TestEnv("same-path");
        await env.WriteConfigAsync(DefaultMixedConfig());
        await using var service = new SimulatorApplicationService(new SimulatorServiceOptions
        {
            ConfigPath = env.ConfigPath,
            StatePath = env.ConfigPath,
        });

        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() => service.InitializeAsync(autoStart: false));
        Assert.Contains("different files", ex.Message);
        Assert.Contains("different files", service.GetStatus().LastError!);
    }

    [Fact]
    public async Task Reload_CancelledWhileSaveIsInFlight_LeavesRuntimeAndScenarioUntouched()
    {
        await using var env = new TestEnv("reload-cancel");
        int port = Wait.GetFreePort();
        await env.WriteConfigAsync(ConfigFactory.Config(
            [
                ConfigFactory.Digital(1001, "RTU-001.BREAKER", initialValue: false),
            ],
            tcpPort: port,
            scenario: new SimulatorScenarioOptions(Enabled: true, IntervalMs: 60)));

        using var enteredCommit = new ManualResetEventSlim(false);
        using var releaseCommit = new ManualResetEventSlim(false);
        var blockingStore = new SimulatorStateStore(
            new AtomicJsonFileStore(_ =>
            {
                enteredCommit.Set();
                releaseCommit.Wait(TimeSpan.FromSeconds(10));
            }));

        await using var service = env.CreateService(
            autoSaveDelay: TimeSpan.FromSeconds(30),
            stateStore: blockingStore);
        await service.InitializeAsync(autoStart: true);

        service.ApplyDigital("RTU-001.BREAKER", true);
        Task saveTask = service.SaveStateAsync();
        Assert.True(enteredCommit.Wait(WaitTimeout), "save did not reach the commit seam");

        using var cts = new CancellationTokenSource();
        Task reloadTask = service.ReloadAsync(cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reloadTask);
        releaseCommit.Set();
        await saveTask;

        Assert.True(service.GetStatus().IsRunning);
        int scenarioChangesAfterCancel = 0;
        service.SignalChanged += change =>
        {
            if (change.Cause == SignalChangeCause.Scenario)
                Interlocked.Increment(ref scenarioChangesAfterCancel);
        };
        await Wait.UntilAsync(
            () => Volatile.Read(ref scenarioChangesAfterCancel) >= 1,
            WaitTimeout,
            "scenario stopped after a canceled reload");
        Assert.True(service.GetStatus().IsRunning);
    }

    [Fact]
    public async Task StartServer_NonLoopbackBind_LogsWarningAndSurfacesItInLastError()
    {
        await using var env = new TestEnv("non-loopback");
        int port = Wait.GetFreePort();
        await env.WriteConfigAsync(ConfigFactory.Config(
            [ConfigFactory.Digital(1001, "RTU-001.BREAKER")],
            tcpPort: port,
            bindAddress: "0.0.0.0"));
        var log = new RecordingLog();
        await using var service = env.CreateService(log: log);

        bool started = await service.InitializeAsync(autoStart: true);
        Assert.True(started);
        Assert.Contains("non-loopback", service.GetStatus().LastError!);
        Assert.True(log.HasEvent("non_loopback_bind"));
        Assert.Contains(service.GetLogEntries(), e => e.Level == "Warning" && e.Message.Contains("TLS", StringComparison.Ordinal));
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
