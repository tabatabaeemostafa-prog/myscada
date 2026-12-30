using Scada.Core;

namespace Scada.Simulator.Domain;

/// <summary>Kind of a simulated signal (mirrors the two phase-0 IEC 104 data types).</summary>
public enum SignalKind
{
    Digital,
    Analog,
}

/// <summary>Inclusive IEC 104 address range (common address + information object address interval) for one signal kind.</summary>
public sealed record SignalAddressRange(int CommonAddress, int StartIoa, int EndIoa)
{
    public bool Contains(int commonAddress, int ioa)
        => commonAddress == CommonAddress && ioa >= StartIoa && ioa <= EndIoa;

    public bool Overlaps(SignalAddressRange other)
        => CommonAddress == other.CommonAddress && StartIoa <= other.EndIoa && other.StartIoa <= EndIoa;

    public override string ToString() => $"ca={CommonAddress}, ioa={StartIoa}..{EndIoa}";
}

/// <summary>Configurable digital and analog address ranges. Defaults: Digital 1001..1999, Analog 2001..2999 on CA 1.</summary>
public sealed record SimulatorAddressRanges(SignalAddressRange Digital, SignalAddressRange Analog)
{
    public const int DefaultCommonAddress = 1;
    public const int DefaultDigitalStartIoa = 1001;
    public const int DefaultDigitalEndIoa = 1999;
    public const int DefaultAnalogStartIoa = 2001;
    public const int DefaultAnalogEndIoa = 2999;

    public static SimulatorAddressRanges Default { get; } = new(
        new SignalAddressRange(DefaultCommonAddress, DefaultDigitalStartIoa, DefaultDigitalEndIoa),
        new SignalAddressRange(DefaultCommonAddress, DefaultAnalogStartIoa, DefaultAnalogEndIoa));

    public SignalAddressRange For(SignalKind kind) => kind == SignalKind.Digital ? Digital : Analog;
}

/// <summary>Optional deterministic value-change scenario (disabled by default in the GUI configuration).</summary>
public sealed record SimulatorScenarioOptions(bool Enabled, int IntervalMs)
{
    public static SimulatorScenarioOptions Default { get; } = new(false, 1000);
}

/// <summary>One signal definition loaded from simulator.config.json (never hard-coded in application code).</summary>
public sealed record SimulatorSignalDefinition(
    string SignalId,
    string DisplayName,
    SignalKind Kind,
    int CommonAddress,
    int Ioa,
    int TypeId,
    SignalValue InitialValue,
    double? MinValue,
    double? MaxValue,
    int Decimals,
    SignalQualitySelection InitialQuality,
    bool Enabled)
{
    public bool IsAnalog => Kind == SignalKind.Analog;

    public string KindText => Kind == SignalKind.Digital ? "Digital" : "Analog";
}

/// <summary>Validated simulator configuration: network endpoint, address ranges, scenario and signals.</summary>
public sealed record SimulatorConfig(
    int SchemaVersion,
    string SimulatorName,
    string BindAddress,
    int TcpPort,
    SimulatorAddressRanges AddressRanges,
    SimulatorScenarioOptions Scenario,
    IReadOnlyList<SimulatorSignalDefinition> Signals)
{
    public const int CurrentSchemaVersion = 1;

    public static SimulatorConfig CreateDefault()
    {
        var digital = new SimulatorSignalDefinition(
            "RTU-001.FEEDER-01.BREAKER.STATUS",
            "Feeder 01 Breaker Status",
            SignalKind.Digital,
            CommonAddress: 1,
            Ioa: 1001,
            TypeId: PointCatalog.DigitalTypeId,
            InitialValue: SignalValue.FromDigital(false),
            MinValue: null,
            MaxValue: null,
            Decimals: 0,
            InitialQuality: SignalQualitySelection.Good,
            Enabled: true);

        var analog = new SimulatorSignalDefinition(
            "RTU-001.FEEDER-01.CURRENT_A",
            "Feeder 01 Current A",
            SignalKind.Analog,
            CommonAddress: 1,
            Ioa: 2001,
            TypeId: PointCatalog.AnalogTypeId,
            InitialValue: SignalValue.FromAnalog(0d),
            MinValue: 0d,
            MaxValue: 1000d,
            Decimals: 2,
            InitialQuality: SignalQualitySelection.Good,
            Enabled: true);

        return new SimulatorConfig(
            CurrentSchemaVersion,
            "RTU-001-Simulator",
            "127.0.0.1",
            2404,
            SimulatorAddressRanges.Default,
            SimulatorScenarioOptions.Default,
            [digital, analog]);
    }
}

/// <summary>Current runtime state of one configured signal (the in-memory Signal State Store row).</summary>
public sealed record SignalState(
    SimulatorSignalDefinition Definition,
    SignalValue Value,
    SignalQualitySelection Quality,
    DateTimeOffset SourceTimestamp,
    DateTimeOffset LastChangedAt,
    DateTimeOffset LastUpdatedAt);

/// <summary>Why a signal state changed.</summary>
public enum SignalChangeCause
{
    User,
    Scenario,
    Reset,
    Reload,
}

/// <summary>Change event published by the state store / change dispatcher after a successful update.</summary>
public sealed record SignalChange(
    SignalState State,
    SignalChangeCause Cause,
    SignalValue PreviousValue,
    SignalQualitySelection PreviousQuality,
    DateTimeOffset ChangedAt);

/// <summary>One bounded in-memory GUI log record (never persisted as history).</summary>
public sealed record SimulatorLogEntry(DateTimeOffset Timestamp, string Level, string Message, string? SignalId = null);

/// <summary>Immutable snapshot of the simulator status for the GUI and tests.</summary>
public sealed record SimulatorStatus(
    bool IsInitialized,
    bool IsRunning,
    string SimulatorName,
    string BindAddress,
    int TcpPort,
    int ConnectedClients,
    int ActiveSignalCount,
    int DigitalCount,
    int AnalogCount,
    int TotalSignalCount,
    string? LastError,
    string? LastChange,
    DateTimeOffset? LastChangeAt,
    DateTimeOffset? LastSaveAt,
    string ConfigPath,
    string StatePath,
    long InterrogationCount)
{
    public static SimulatorStatus Empty(string configPath, string statePath) => new(
        IsInitialized: false,
        IsRunning: false,
        SimulatorName: string.Empty,
        BindAddress: "127.0.0.1",
        TcpPort: 2404,
        ConnectedClients: 0,
        ActiveSignalCount: 0,
        DigitalCount: 0,
        AnalogCount: 0,
        TotalSignalCount: 0,
        LastError: null,
        LastChange: null,
        LastChangeAt: null,
        LastSaveAt: null,
        ConfigPath: configPath,
        StatePath: statePath,
        InterrogationCount: 0);
}

/// <summary>Persisted per-signal last state (simulator.state.json). Not a history record.</summary>
public sealed record PersistedSignalState(
    string SignalId,
    SignalValue Value,
    string Quality,
    DateTimeOffset SourceTimestamp,
    DateTimeOffset LastChangedAt,
    DateTimeOffset LastUpdatedAt);

/// <summary>Deserialized simulator.state.json document.</summary>
public sealed record PersistedSimulatorState(
    int SchemaVersion,
    DateTimeOffset? LastSaveTimestamp,
    IReadOnlyList<PersistedSignalState> Signals);

/// <summary>Result of loading the state file, including whether the backup had to be used.</summary>
public sealed record StateLoadResult(
    PersistedSimulatorState? State,
    bool RecoveredFromBackup,
    string? Warning);
