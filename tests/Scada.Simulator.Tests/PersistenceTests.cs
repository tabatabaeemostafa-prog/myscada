using System.Text;
using Scada.Core;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;
using Scada.Simulator.Tests.Support;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Tests;

public class PersistenceTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    private static PersistedSimulatorState StateFor(string signalId, bool digital, string quality = "Good")
    {
        return new PersistedSimulatorState(
            1,
            BaseTime,
            [
                new PersistedSignalState(signalId, SignalValue.FromDigital(digital), quality, BaseTime.AddSeconds(-5), BaseTime.AddSeconds(-4), BaseTime.AddSeconds(-3)),
            ]);
    }

    [Fact]
    public async Task Config_WriteAndLoad_RoundTripsAllFields()
    {
        using var temp = new TempDir("config-roundtrip");
        string path = temp.Combine("config", "simulator.config.json");
        SimulatorConfig original = ConfigFactory.Config(
        [
            ConfigFactory.Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS", initialValue: true, quality: "Bad"),
            ConfigFactory.Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5, min: -100, max: 500, decimals: 3, quality: "Substituted"),
            ConfigFactory.Digital(1002, "RTU-001.FEEDER-02.BREAKER.STATUS", enabled: false),
        ],
        tcpPort: 2504,
        scenario: new SimulatorScenarioOptions(true, 250),
        name: "RTU-TEST");

        var store = new SimulatorConfigStore();
        await store.SaveAsync(path, original);
        ConfigLoadResult? loaded = await store.LoadAsync(path);

        Assert.NotNull(loaded);
        Assert.False(loaded!.RecoveredFromBackup);
        Assert.Equal(original.SchemaVersion, loaded.Config.SchemaVersion);
        Assert.Equal(original.SimulatorName, loaded.Config.SimulatorName);
        Assert.Equal(original.BindAddress, loaded.Config.BindAddress);
        Assert.Equal(original.TcpPort, loaded.Config.TcpPort);
        Assert.Equal(original.AddressRanges, loaded.Config.AddressRanges);
        Assert.Equal(original.Scenario, loaded.Config.Scenario);
        Assert.Equal(original.Signals, loaded.Config.Signals);
        string json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains("\"addressRanges\"", json);
        Assert.Contains("\"signals\"", json);
    }

    [Fact]
    public async Task State_SaveLoadReload_RoundTripsAndStoresOnlyLatestState()
    {
        using var temp = new TempDir("state-roundtrip");
        string path = temp.Combine("state", "simulator.state.json");
        var store = new SimulatorStateStore();
        PersistedSimulatorState state = StateFor("RTU-001.FEEDER-01.BREAKER.STATUS", true, "CommunicationLost");

        await store.SaveAsync(path, state);
        StateLoadResult loaded = await store.LoadAsync(path);

        Assert.NotNull(loaded.State);
        Assert.False(loaded.RecoveredFromBackup);
        Assert.Null(loaded.Warning);
        PersistedSignalState signal = Assert.Single(loaded.State!.Signals);
        Assert.Equal("RTU-001.FEEDER-01.BREAKER.STATUS", signal.SignalId);
        Assert.Equal(ValueType.Digital, signal.Value.Type);
        Assert.True(signal.Value.Digital);
        Assert.Equal("CommunicationLost", signal.Quality);
        Assert.Equal(state.LastSaveTimestamp, loaded.State.LastSaveTimestamp);
        Assert.Equal(BaseTime.AddSeconds(-5), signal.SourceTimestamp);
        Assert.Equal(BaseTime.AddSeconds(-4), signal.LastChangedAt);
        Assert.Equal(BaseTime.AddSeconds(-3), signal.LastUpdatedAt);
        Assert.Equal(TimeSpan.Zero, signal.LastUpdatedAt.Offset);

        string json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.DoesNotContain("history", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("trend", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("log", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, CountOccurrences(json, "\"signalId\""));
        Assert.DoesNotContain(temp.Entries(), e => Path.GetFileName(e).Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task State_MissingFile_ReturnsNullWithoutWarningOrError()
    {
        using var temp = new TempDir("state-missing");
        string path = temp.Combine("state", "simulator.state.json");

        StateLoadResult result = await new SimulatorStateStore().LoadAsync(path);

        Assert.Null(result.State);
        Assert.False(result.RecoveredFromBackup);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task State_CorruptJsonWithValidBackup_RecoversFromBackup()
    {
        using var temp = new TempDir("state-backup");
        string path = temp.Combine("state", "simulator.state.json");
        var store = new SimulatorStateStore();
        PersistedSimulatorState first = StateFor("RTU-001.SIG", false);
        PersistedSimulatorState second = StateFor("RTU-001.SIG", true);

        await store.SaveAsync(path, first);
        await store.SaveAsync(path, second);
        Assert.True(File.Exists(AtomicJsonFileStore.BackupPath(path)));
        await File.WriteAllTextAsync(path, "{ this is not valid json ");

        StateLoadResult recovered = await store.LoadAsync(path);
        Assert.True(recovered.RecoveredFromBackup);
        Assert.NotNull(recovered.State);
        Assert.False(Assert.Single(recovered.State!.Signals).Value.Digital); // backup holds the first version
        Assert.NotNull(recovered.Warning);
        Assert.Contains("invalid", recovered.Warning!, StringComparison.OrdinalIgnoreCase);

        // Reading from backup repairs the main file and keeps the existing backup intact.
        string backupPath = AtomicJsonFileStore.BackupPath(path);
        string backupAfterRecovery = await File.ReadAllTextAsync(backupPath);
        Assert.True(SimulatorStateJson.TryParse(backupAfterRecovery, out PersistedSimulatorState? backupState, out _));
        Assert.False(Assert.Single(backupState!.Signals).Value.Digital);
        StateLoadResult afterRepair = await store.LoadAsync(path);
        Assert.False(afterRepair.RecoveredFromBackup);
        Assert.False(Assert.Single(afterRepair.State!.Signals).Value.Digital);

        // Saving the next state keeps a valid backup chain (the backup is not replaced by a corrupt main).
        await store.SaveAsync(path, second);
        StateLoadResult repaired = await store.LoadAsync(path);
        Assert.False(repaired.RecoveredFromBackup);
        Assert.True(Assert.Single(repaired.State!.Signals).Value.Digital);
        string backupJson = await File.ReadAllTextAsync(backupPath);
        Assert.True(SimulatorStateJson.TryParse(backupJson, out PersistedSimulatorState? validBackup, out _));
        Assert.False(Assert.Single(validBackup!.Signals).Value.Digital);
    }

    [Fact]
    public async Task State_CorruptMainAndBackup_ReturnsNullWithWarning_AndDoesNotTouchConfig()
    {
        using var temp = new TempDir("state-both-corrupt");
        string configPath = temp.Combine("config", "simulator.config.json");
        string statePath = temp.Combine("state", "simulator.state.json");
        var configStore = new SimulatorConfigStore();
        await configStore.SaveAsync(configPath, ConfigFactory.Config([ConfigFactory.Digital(1001)]));
        byte[] configBefore = await File.ReadAllBytesAsync(configPath);

        var stateStore = new SimulatorStateStore();
        await stateStore.SaveAsync(statePath, StateFor("RTU-001.DIGITAL.1001", false));
        await stateStore.SaveAsync(statePath, StateFor("RTU-001.DIGITAL.1001", true));
        await File.WriteAllTextAsync(statePath, "{ broken");
        await File.WriteAllTextAsync(AtomicJsonFileStore.BackupPath(statePath), "also broken");

        StateLoadResult result = await stateStore.LoadAsync(statePath);
        Assert.Null(result.State);
        Assert.False(result.RecoveredFromBackup);
        Assert.NotNull(result.Warning);

        Assert.Equal(configBefore, await File.ReadAllBytesAsync(configPath));
        ConfigLoadResult? config = await configStore.LoadAsync(configPath);
        Assert.NotNull(config);
        Assert.Single(config!.Config.Signals);
    }

    [Fact]
    public async Task State_LeftoverTempFileFromInterruptedWrite_IsIgnored()
    {
        using var temp = new TempDir("state-temp");
        string path = temp.Combine("state", "simulator.state.json");
        var store = new SimulatorStateStore();
        await store.SaveAsync(path, StateFor("RTU-001.SIG", true));
        await File.WriteAllTextAsync(path + ".tmp-deadbeef", "{ partial write");

        StateLoadResult result = await store.LoadAsync(path);

        Assert.False(result.RecoveredFromBackup);
        Assert.NotNull(result.State);
        Assert.True(Assert.Single(result.State!.Signals).Value.Digital);
    }

    [Fact]
    public async Task AtomicWrite_ReplacesAtomically_AndKeepsPreviousVersionAsBackup()
    {
        using var temp = new TempDir("state-atomic");
        string path = temp.Combine("state", "simulator.state.json");
        var store = new SimulatorStateStore();
        PersistedSimulatorState first = StateFor("RTU-001.SIG", false);
        PersistedSimulatorState second = StateFor("RTU-001.SIG", true);

        await store.SaveAsync(path, first);
        await store.SaveAsync(path, second);

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(AtomicJsonFileStore.BackupPath(path)));
        Assert.Contains("\"value\": true", await File.ReadAllTextAsync(path));
        Assert.Contains("\"value\": false", await File.ReadAllTextAsync(AtomicJsonFileStore.BackupPath(path)));
        Assert.DoesNotContain(temp.Entries(), e => Path.GetFileName(e).Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AtomicWrite_SimulatedPermissionError_ThrowsStorageException_AndLeavesOriginalIntact()
    {
        using var temp = new TempDir("state-permission");
        string path = temp.Combine("state", "simulator.state.json");
        var normal = new SimulatorStateStore();
        await normal.SaveAsync(path, StateFor("RTU-001.SIG", false));
        byte[] before = await File.ReadAllBytesAsync(path);

        var failingStore = new AtomicJsonFileStore(_ => throw new UnauthorizedAccessException("Access denied (simulated)."));
        var store = new SimulatorStateStore(failingStore);

        StorageException ex = await Assert.ThrowsAsync<StorageException>(() => store.SaveAsync(path, StateFor("RTU-001.SIG", true)));
        Assert.IsType<UnauthorizedAccessException>(ex.InnerException);
        Assert.Contains("simulator.state.json", ex.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.DoesNotContain(temp.Entries(), e => Path.GetFileName(e).Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AtomicWrite_SimulatedDiskFull_ThrowsStorageException_AndLeavesOriginalIntact()
    {
        using var temp = new TempDir("state-diskfull");
        string path = temp.Combine("state", "simulator.state.json");
        var normal = new SimulatorStateStore();
        await normal.SaveAsync(path, StateFor("RTU-001.SIG", false));
        byte[] before = await File.ReadAllBytesAsync(path);

        var failingStore = new AtomicJsonFileStore(_ => throw new IOException("There is not enough space on the disk (simulated)."));
        var store = new SimulatorStateStore(failingStore);

        StorageException ex = await Assert.ThrowsAsync<StorageException>(() => store.SaveAsync(path, StateFor("RTU-001.SIG", true)));
        Assert.IsType<IOException>(ex.InnerException);
        Assert.Contains("not enough space", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.DoesNotContain(temp.Entries(), e => Path.GetFileName(e).Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AtomicWrite_InvalidPath_ThrowsStorageException()
    {
        using var temp = new TempDir("state-invalidpath");
        string fileAsDirectory = temp.Combine("blocker");
        await File.WriteAllTextAsync(fileAsDirectory, "not a directory");
        string path = Path.Combine(fileAsDirectory, "simulator.state.json");

        StorageException ex = await Assert.ThrowsAsync<StorageException>(() =>
            new SimulatorStateStore().SaveAsync(path, StateFor("RTU-001.SIG", true)));
        Assert.Contains("Failed to", ex.Message);
    }

    [Fact]
    public async Task State_NewerSchemaVersion_IsRejectedWithClearMessage()
    {
        using var temp = new TempDir("state-schema");
        string path = temp.Combine("state", "simulator.state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """{ "schemaVersion": 99, "signals": [] }""");

        StateLoadResult result = await new SimulatorStateStore().LoadAsync(path);
        Assert.Null(result.State);
        Assert.NotNull(result.Warning);
        Assert.Contains("schemaVersion 99", result.Warning!);

        Assert.False(SimulatorStateJson.TryParse("""{ "schemaVersion": 0, "signals": [] }""", out _, out string? error));
        Assert.Contains("schemaVersion", error!);
        Assert.False(SimulatorStateJson.TryParse("""{ "schemaVersion": 1 }""", out _, out error));
        Assert.Contains("signals", error!);
    }

    [Fact]
    public async Task Config_NewerOrInvalidSchemaVersion_IsRejectedWithClearMessage()
    {
        using var temp = new TempDir("config-schema");
        string path = temp.Combine("config", "simulator.config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """{ "schemaVersion": 99, "signals": [] }""");

        SimulatorConfigurationException ex = await Assert.ThrowsAsync<SimulatorConfigurationException>(() =>
            new SimulatorConfigStore().LoadAsync(path));
        Assert.Contains("schemaVersion 99", ex.Message);
    }

    [Fact]
    public void MigrationHooks_ExistAndAreStableForCurrentSchema()
    {
        const string json = """{ "schemaVersion": 1 }""";
        Assert.Equal(json, SimulatorJsonSchema.MigrateConfig(json, 1));
        Assert.Equal(json, SimulatorJsonSchema.MigrateState(json, 1));
        Assert.Equal(1, SimulatorJsonSchema.CurrentConfigVersion);
        Assert.Equal(1, SimulatorJsonSchema.CurrentStateVersion);
    }

    [Fact]
    public async Task State_WriteNeverModifiesConfigFile()
    {
        using var temp = new TempDir("state-config-untouched");
        string configPath = temp.Combine("config", "simulator.config.json");
        string statePath = temp.Combine("state", "simulator.state.json");
        var configStore = new SimulatorConfigStore();
        await configStore.SaveAsync(configPath, ConfigFactory.Config([ConfigFactory.Digital(1001), ConfigFactory.Analog(2001)]));
        byte[] configBefore = await File.ReadAllBytesAsync(configPath);
        DateTimeOffset configWritten = File.GetLastWriteTimeUtc(configPath);

        var stateStore = new SimulatorStateStore();
        await stateStore.SaveAsync(statePath, StateFor("RTU-001.DIGITAL.1001", true));
        await stateStore.SaveAsync(statePath, StateFor("RTU-001.DIGITAL.1001", false));

        Assert.Equal(configBefore, await File.ReadAllBytesAsync(configPath));
        Assert.Equal(configWritten, File.GetLastWriteTimeUtc(configPath));
    }

    [Fact]
    public async Task AtomicWrite_Cancellation_PropagatesOperationCanceled_NotStorageException()
    {
        using var temp = new TempDir("state-cancel");
        string path = temp.Combine("state", "simulator.state.json");
        var store = new SimulatorStateStore(
            new AtomicJsonFileStore(_ => throw new OperationCanceledException("cancelled (simulated).")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(path, StateFor("RTU-001.SIG", true)));
        Assert.False(File.Exists(path));
        Assert.DoesNotContain(temp.Entries(), e => Path.GetFileName(e).Contains(".tmp-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task State_OversizedFile_IsRejectedWithWarningInsteadOfReadingIt()
    {
        using var temp = new TempDir("state-oversized");
        string path = temp.Combine("state", "simulator.state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, new string(' ', AtomicJsonFileStore.MaxFileBytes + 1));

        StateLoadResult result = await new SimulatorStateStore().LoadAsync(path);

        Assert.Null(result.State);
        Assert.NotNull(result.Warning);
        Assert.Contains("maximum supported size", result.Warning!);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
