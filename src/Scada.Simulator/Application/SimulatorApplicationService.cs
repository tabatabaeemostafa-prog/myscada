using System.Globalization;
using System.Net;
using Scada.Core;
using Scada.Protocol.Iec104;
using Scada.Simulator.Domain;
using Scada.Simulator.Storage;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Application;

/// <summary>Paths and timing options for <see cref="SimulatorApplicationService"/>; paths default relative to the working directory.</summary>
public sealed record SimulatorServiceOptions
{
    public string ConfigPath { get; init; } = "config/simulator.config.json";

    public string StatePath { get; init; } = "state/simulator.state.json";

    public TimeSpan AutoSaveDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    public bool CreateDefaultConfigIfMissing { get; init; } = true;

    public int EventLogCapacity { get; init; } = 200;
}

/// <summary>
/// Application service that orchestrates the simulator: it is the only path for value/quality changes.
/// Order of an update: validate -> Signal State Store -> Change Event Dispatcher -> IEC 104 adapter
/// (spontaneous transmission when a client is registered) -> bounded GUI log -> debounced atomic state save.
/// It also owns configuration/state loading, reset, reload, server start/stop and the optional scenario loop.
/// </summary>
public sealed class SimulatorApplicationService : IAsyncDisposable
{
    private static readonly TimeSpan DisposeSaveTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ScenarioStopTimeout = TimeSpan.FromSeconds(2);
    private const int MaxConsecutiveAutoSaveFailures = 3;

    private readonly SimulatorServiceOptions _options;
    private readonly IPhase0Log _log;
    private readonly TimeProvider _timeProvider;
    private readonly SimulatorConfigStore _configStore;
    private readonly SimulatorStateStore _stateStore;
    private readonly object _gate = new();
    private readonly object _logGate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly SemaphoreSlim _serverGate = new(1, 1);
    private readonly List<SimulatorLogEntry> _entries = new();

    private SimulatorConfig? _config;
    private SignalStateStore? _stateStoreRuntime;
    private ChangeEventDispatcher? _dispatcher;
    private Iec104StationServer? _stationServer;
    private IDisposable? _subscription;
    private bool _initialized;
    private bool _running;
    private bool _disposed;

    private long _changeVersion;
    private long _savedVersion;
    private long _saveCount;
    private string? _lastError;
    private string? _lastChange;
    private DateTimeOffset? _lastChangeAt;
    private DateTimeOffset? _lastSaveAt;
    private CancellationTokenSource? _autoSaveCts;
    private int _autoSaveFailureCount;
    private bool _autoSaveSuspended;
    private CancellationTokenSource? _scenarioCts;
    private Task? _scenarioTask;

    public SimulatorApplicationService(
        SimulatorServiceOptions options,
        IPhase0Log? log = null,
        TimeProvider? timeProvider = null,
        SimulatorConfigStore? configStore = null,
        SimulatorStateStore? stateStore = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? NullPhase0Log.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _configStore = configStore ?? new SimulatorConfigStore();
        _stateStore = stateStore ?? new SimulatorStateStore();
    }

    /// <summary>Raised whenever status fields (running, clients, counts, errors, last save/change) may have changed.</summary>
    public event Action? StatusChanged;

    /// <summary>Raised for every applied change (user, scenario or reset).</summary>
    public event Action<SignalChange>? SignalChanged;

    /// <summary>Raised for every bounded in-memory log entry (changes, saves, storage/server errors).</summary>
    public event Action<SimulatorLogEntry>? LogEntryAdded;

    /// <summary>Raised after initialization or a successful reload, when the signal list was replaced.</summary>
    public event Action? SignalsReplaced;

    public string ConfigPath => _options.ConfigPath;

    public string StatePath => _options.StatePath;

    public bool IsInitialized
    {
        get
        {
            lock (_gate)
                return _initialized;
        }
    }

    /// <summary>True when at least one applied change has not yet been written to the state file.</summary>
    public bool HasPendingChanges
    {
        get
        {
            lock (_gate)
                return _initialized && _changeVersion != _savedVersion;
        }
    }

    /// <summary>Number of successful state file writes (explicit and auto-save), used by tests and diagnostics.</summary>
    public long SaveCount => Interlocked.Read(ref _saveCount);

    /// <summary>
    /// Loads configuration (creating the default file once when missing) and state (with backup recovery),
    /// builds the runtime and optionally starts the IEC 104 server. Returns whether the server is running.
    /// Invalid configuration and storage failures are recorded in LastError and rethrown.
    /// </summary>
    public async Task<bool> InitializeAsync(bool autoStart = true, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_initialized)
                throw new InvalidOperationException("The simulator is already initialized.");
            if (_disposed)
                throw new ObjectDisposedException(nameof(SimulatorApplicationService));
        }

        string configFullPath = string.Empty;
        string stateFullPath = string.Empty;
        try
        {
            configFullPath = Path.GetFullPath(_options.ConfigPath);
            stateFullPath = Path.GetFullPath(_options.StatePath);
        }
        catch (Exception)
        {
            // Invalid paths are reported later by the storage layer with a clear error message.
        }

        if (configFullPath.Length > 0 &&
            string.Equals(configFullPath, stateFullPath, StringComparison.OrdinalIgnoreCase))
        {
            var samePath = new ArgumentException("Configuration path and state path must refer to different files.");
            RecordError("config_invalid_path", samePath.Message, samePath);
            throw samePath;
        }

        ConfigLoadResult? loaded;
        try
        {
            loaded = await _configStore.LoadAsync(_options.ConfigPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SimulatorConfigurationException or StorageException)
        {
            RecordError("config_load_failed", ex.Message, ex);
            throw;
        }

        var notes = new List<string>();
        SimulatorConfig config;
        if (loaded is null)
        {
            if (!_options.CreateDefaultConfigIfMissing)
            {
                var missing = new SimulatorConfigurationException(
                    $"Configuration file '{Path.GetFullPath(_options.ConfigPath)}' was not found.");
                RecordError("config_load_failed", missing.Message, missing);
                throw missing;
            }

            config = SimulatorConfig.CreateDefault();
            try
            {
                await _configStore.SaveAsync(_options.ConfigPath, config, ct).ConfigureAwait(false);
            }
            catch (StorageException ex)
            {
                RecordError("config_create_failed", $"Failed to create default configuration at '{Path.GetFullPath(_options.ConfigPath)}': {ex.Message}", ex);
                throw;
            }

            AddLog("Info", "config_created", $"Default configuration created at '{Path.GetFullPath(_options.ConfigPath)}'.", null);
        }
        else
        {
            config = loaded.Config;
            if (loaded.Warning is not null)
                notes.Add(loaded.Warning);
        }

        StateLoadResult stateResult;
        string? stateLoadError = null;
        try
        {
            stateResult = await _stateStore.LoadAsync(_options.StatePath, ct).ConfigureAwait(false);
        }
        catch (StorageException ex)
        {
            stateLoadError = $"Failed to load state from '{Path.GetFullPath(_options.StatePath)}': {ex.Message}";
            RecordError("state_load_failed", stateLoadError, ex);
            stateResult = new StateLoadResult(null, false, null);
        }

        if (stateResult.Warning is not null)
            notes.Add(stateResult.Warning);

        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SimulatorApplicationService));
        }

        RuntimeBuildResult built = BuildRuntime(config, stateResult.State, Now());
        notes.AddRange(built.Warnings);

        bool committed = false;
        try
        {
            lock (_gate)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(SimulatorApplicationService));

                _config = config;
                _stateStoreRuntime = built.Store;
                _dispatcher = built.Dispatcher;
                _stationServer = built.Server;
                _subscription = built.Subscription;
                _initialized = true;
                _running = false;
                _changeVersion = 0;
                _savedVersion = 0;
                _autoSaveFailureCount = 0;
                _autoSaveSuspended = false;
                _lastError = stateLoadError is not null
                    ? (notes.Count > 0 ? $"{stateLoadError} | {string.Join(" | ", notes)}" : stateLoadError)
                    : (notes.Count > 0 ? string.Join(" | ", notes) : null);
                _lastChange = null;
                _lastChangeAt = null;
                _lastSaveAt = null;
                committed = true;
            }
        }
        finally
        {
            if (!committed)
            {
                built.Subscription.Dispose();
                built.Server.Dispose();
            }
        }

        foreach (string note in notes)
            AddLog("Warning", "state_or_config_warning", note, null);

        int restored = built.Store.Snapshot().Count(s =>
            stateResult.State is not null && stateResult.State.Signals.Any(p => p.SignalId == s.Definition.SignalId));
        AddLog(
            "Info",
            "simulator_initialized",
            $"Simulator '{config.SimulatorName}' initialized with {config.Signals.Count} signals ({config.Signals.Count(s => s.Enabled)} enabled) on {config.BindAddress}:{config.TcpPort}; restored state for {restored} signals.",
            null);

        Raise(SignalsReplaced, nameof(SignalsReplaced));

        if (autoStart)
        {
            bool started = await StartServerAsync(ct).ConfigureAwait(false);
            RaiseStatusChanged();
            return started;
        }

        RaiseStatusChanged();
        return false;
    }

    /// <summary>Returns a consistent snapshot of every configured signal in configuration order.</summary>
    public IReadOnlyList<SignalState> GetSignals()
    {
        lock (_gate)
            return _stateStoreRuntime?.Snapshot() ?? Array.Empty<SignalState>();
    }

    /// <summary>Returns the loaded configuration, or null before initialization.</summary>
    public SimulatorConfig? GetConfig()
    {
        lock (_gate)
            return _config;
    }

    public IReadOnlyList<SimulatorLogEntry> GetLogEntries()
    {
        lock (_logGate)
            return _entries.ToArray();
    }

    /// <summary>Clears the last error text (the next failure sets it again).</summary>
    public void ClearError()
    {
        lock (_gate)
            _lastError = null;
        RaiseStatusChanged();
    }

    public SimulatorStatus GetStatus()
    {
        lock (_gate)
        {
            SimulatorConfig? config = _config;
            int digital = config?.Signals.Count(s => s.Kind == SignalKind.Digital) ?? 0;
            int analog = config?.Signals.Count(s => s.Kind == SignalKind.Analog) ?? 0;
            int active = config?.Signals.Count(s => s.Enabled) ?? 0;
            int clients = _stationServer is null ? 0 : _stationServer.OpenConnections;
            long interrogations = _stationServer?.InterrogationCount ?? 0;

            return new SimulatorStatus(
                IsInitialized: _initialized,
                IsRunning: _running,
                SimulatorName: config?.SimulatorName ?? string.Empty,
                BindAddress: config?.BindAddress ?? "127.0.0.1",
                TcpPort: config?.TcpPort ?? 2404,
                ConnectedClients: clients,
                ActiveSignalCount: active,
                DigitalCount: digital,
                AnalogCount: analog,
                TotalSignalCount: config?.Signals.Count ?? 0,
                LastError: _lastError,
                LastChange: _lastChange,
                LastChangeAt: _lastChangeAt,
                LastSaveAt: _lastSaveAt,
                ConfigPath: _options.ConfigPath,
                StatePath: _options.StatePath,
                InterrogationCount: interrogations);
        }
    }

    /// <summary>
    /// Validates and applies one user change. For digital signals pass <paramref name="digitalValue"/>; for analog
    /// signals pass <paramref name="analogText"/> (invariant culture). When <paramref name="qualityName"/> is null
    /// or empty the current quality is kept. Throws <see cref="SignalValidationException"/> or
    /// <see cref="SignalNotFoundException"/> without changing anything when the input is invalid.
    /// </summary>
    public SignalChange Apply(string signalId, bool? digitalValue, string? analogText, string? qualityName)
    {
        return ApplyCore(
            signalId,
            current =>
            {
                if (current.Definition.Kind == SignalKind.Digital)
                {
                    if (digitalValue is null)
                        throw new SignalValidationException($"Signal '{signalId}' is digital; a true/false value is required.");

                    return SignalValue.FromDigital(digitalValue.Value);
                }

                if (analogText is null)
                    throw new SignalValidationException($"Signal '{signalId}' is analog; a numeric value is required.");

                return SignalValue.FromAnalog(SimulatorConfigValidator.ParseAnalogInput(current.Definition, analogText));
            },
            qualityName,
            SignalChangeCause.User);
    }

    public SignalChange ApplyDigital(string signalId, bool value, string? qualityName = null)
        => Apply(signalId, value, null, qualityName);

    public SignalChange ApplyAnalogText(string signalId, string analogText, string? qualityName = null)
        => Apply(signalId, null, analogText, qualityName);

    public SignalChange ApplyAnalog(string signalId, double value, string? qualityName = null)
    {
        return ApplyCore(
            signalId,
            current =>
            {
                if (current.Definition.Kind != SignalKind.Analog)
                    throw new SignalValidationException($"Signal '{signalId}' is digital; a true/false value is required.");

                return SignalValue.FromAnalog(value);
            },
            qualityName,
            SignalChangeCause.User);
    }

    public SignalChange ApplyQuality(string signalId, string qualityName)
    {
        if (string.IsNullOrWhiteSpace(qualityName))
            throw new SignalValidationException("Quality must not be empty.");

        return ApplyCore(signalId, current => current.Value, qualityName, SignalChangeCause.User);
    }

    /// <summary>
    /// Resets one signal to the last state persisted on disk for that signal (when present and valid for the
    /// current definition), otherwise to its configured initial value/quality. Applied as a Reset change event.
    /// </summary>
    public async Task<SignalChange> ResetSignalAsync(string signalId, CancellationToken ct = default)
    {
        SimulatorSignalDefinition definition;
        lock (_gate)
        {
            EnsureInitializedLocked();
            definition = _stateStoreRuntime!.GetDefinition(signalId);
        }

        PersistedSimulatorState? persisted = null;
        try
        {
            StateLoadResult loaded = await _stateStore.LoadAsync(_options.StatePath, ct).ConfigureAwait(false);
            persisted = loaded.State;
        }
        catch (StorageException ex)
        {
            RecordError("state_load_failed", $"Failed to load state from '{Path.GetFullPath(_options.StatePath)}' before reset: {ex.Message}", ex);
            // Abort the reset: falling back to the initial value could overwrite recoverable persisted state.
            throw;
        }

        SignalValue targetValue = definition.InitialValue;
        SignalQualitySelection targetQuality = definition.InitialQuality;
        if (persisted is not null)
        {
            PersistedSignalState? saved = persisted.Signals.FirstOrDefault(s => string.Equals(s.SignalId, signalId, StringComparison.Ordinal));
            if (saved is not null && SignalQualitySelection.TryParse(saved.Quality, out SignalQualitySelection savedQuality, out _))
            {
                try
                {
                    targetValue = SimulatorConfigValidator.NormalizeAndValidateValue(definition, saved.Value);
                    targetQuality = savedQuality;
                }
                catch (SignalValidationException)
                {
                    // The persisted value no longer fits the configuration: fall back to the initial value.
                }
            }
        }

        SignalChange change;
        lock (_gate)
        {
            EnsureInitializedLocked();
            change = ApplyMutationLocked(signalId, _ => targetValue, targetQuality.Name, SignalChangeCause.Reset);
        }

        PublishChangeNotifications(change, scheduleAutoSave: true, raiseStatusChanged: false);
        AddLog(
            "Info",
            "signal_reset",
            $"Signal '{signalId}' reset to persisted state or initial value: {change.State.Value.ToDisplayString()} ({change.State.Quality.Name}).",
            signalId);
        RaiseStatusChanged();
        return change;
    }

    /// <summary>
    /// Re-reads configuration and state from disk after validation. An invalid configuration or unreadable file
    /// leaves the current runtime untouched and reports the error. On success the runtime is rebuilt (restarting
    /// the server when it was running). Returns whether the server is running after the reload.
    /// </summary>
    public async Task<bool> ReloadAsync(CancellationToken ct = default)
    {
        lock (_gate)
            EnsureInitializedLocked();

        ConfigLoadResult? loaded;
        try
        {
            loaded = await _configStore.LoadAsync(_options.ConfigPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SimulatorConfigurationException or StorageException)
        {
            RecordError("reload_failed", ex.Message, ex);
            throw;
        }

        if (loaded is null)
        {
            var missing = new SimulatorConfigurationException(
                $"Configuration file '{Path.GetFullPath(_options.ConfigPath)}' was not found.");
            RecordError("reload_failed", missing.Message, missing);
            throw missing;
        }

        StateLoadResult stateResult;
        try
        {
            stateResult = await _stateStore.LoadAsync(_options.StatePath, ct).ConfigureAwait(false);
        }
        catch (StorageException ex)
        {
            RecordError("reload_failed", $"Failed to load state from '{Path.GetFullPath(_options.StatePath)}': {ex.Message}", ex);
            throw;
        }

        RuntimeBuildResult built = BuildRuntime(loaded.Config, stateResult.State, Now());
        var notes = new List<string>();
        if (loaded.Warning is not null)
            notes.Add(loaded.Warning);
        if (stateResult.Warning is not null)
            notes.Add(stateResult.Warning);
        notes.AddRange(built.Warnings);

        bool wasRunning;
        lock (_gate)
            wasRunning = _running;

        bool startSucceeded = true;
        bool swapped = false;
        bool serverGateTaken = false;
        bool saveGateTaken = false;
        try
        {
            // Acquire both gates before stopping anything so a canceled reload cannot leave a partial runtime.
            await _serverGate.WaitAsync(ct).ConfigureAwait(false);
            serverGateTaken = true;
            await _saveGate.WaitAsync(ct).ConfigureAwait(false);
            saveGateTaken = true;

            await CancelScenarioAsync().ConfigureAwait(false);

            Iec104StationServer? oldServer;
            IDisposable? oldSubscription;
            CancellationTokenSource? pendingAutoSave;
            lock (_gate)
            {
                oldServer = _stationServer;
                oldSubscription = _subscription;
                pendingAutoSave = _autoSaveCts;
                _autoSaveCts = null;
                _running = false;
                _stationServer = null;
                _subscription = null;
            }

            if (pendingAutoSave is not null)
            {
                try
                {
                    pendingAutoSave.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The timer already completed and disposed its source.
                }
            }

            oldServer?.Stop();
            oldSubscription?.Dispose();

            lock (_gate)
            {
                _config = loaded.Config;
                _stateStoreRuntime = built.Store;
                _dispatcher = built.Dispatcher;
                _stationServer = built.Server;
                _subscription = built.Subscription;
                _changeVersion = 0;
                _savedVersion = 0;
                _autoSaveFailureCount = 0;
                _autoSaveSuspended = false;
                _lastError = notes.Count > 0 ? string.Join(" | ", notes) : null;
                swapped = true;
            }

            if (wasRunning)
                startSucceeded = StartServerCore();
        }
        finally
        {
            if (!swapped)
            {
                built.Subscription.Dispose();
                built.Server.Dispose();
            }

            if (saveGateTaken)
                _saveGate.Release();
            if (serverGateTaken)
                _serverGate.Release();
        }

        foreach (string note in notes)
            AddLog("Warning", "reload_warning", note, null);

        AddLog(
            "Info",
            "configuration_reloaded",
            $"Configuration reloaded from '{Path.GetFullPath(_options.ConfigPath)}': {loaded.Config.Signals.Count} signals ({loaded.Config.Signals.Count(s => s.Enabled)} enabled).",
            null);

        Raise(SignalsReplaced, nameof(SignalsReplaced));
        RaiseStatusChanged();
        return wasRunning ? startSucceeded : true;
    }

    /// <summary>Explicit immediate atomic save of the latest state (always writes, even when nothing is dirty).</summary>
    public Task SaveStateAsync(CancellationToken ct = default) => SaveStateCoreAsync(onlyIfDirty: false, ct);

    /// <summary>Writes the pending debounced auto-save immediately, if any change is still unsaved.</summary>
    public Task FlushPendingSaveAsync(CancellationToken ct = default) => SaveStateCoreAsync(onlyIfDirty: true, ct);

    public async Task<bool> StartServerAsync(CancellationToken ct = default)
    {
        await _serverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return StartServerCore();
        }
        finally
        {
            _serverGate.Release();
        }
    }

    public async Task StopServerAsync(CancellationToken ct = default)
    {
        await _serverGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopServerCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _serverGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? autoSave;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            autoSave = _autoSaveCts;
            _autoSaveCts = null;
        }

        if (autoSave is not null)
        {
            try
            {
                autoSave.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished and disposed.
            }
        }

        bool gateTaken = await _serverGate.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        try
        {
            await StopServerCoreAsync().ConfigureAwait(false);

            if (_initialized)
            {
                try
                {
                    using var cts = new CancellationTokenSource(DisposeSaveTimeout);
                    await SaveStateCoreAsync(onlyIfDirty: true, cts.Token, allowDisposed: true).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is StorageException or OperationCanceledException)
                {
                    // Storage error is already recorded in LastError/log; dispose must not throw.
                }
            }

            IDisposable? subscription;
            Iec104StationServer? server;
            lock (_gate)
            {
                subscription = _subscription;
                _subscription = null;
                server = _stationServer;
                _stationServer = null;
            }

            subscription?.Dispose();
            try
            {
                server?.Dispose();
            }
            catch (Exception ex)
            {
                _log.Warn("station_dispose_failed", new Dictionary<string, object?>
                {
                    ["error_type"] = ex.GetType().Name,
                    ["detail"] = ex.Message,
                });
            }
        }
        finally
        {
            if (gateTaken)
                _serverGate.Release();
        }
    }

    private SignalChange ApplyCore(
        string signalId,
        Func<SignalState, SignalValue> resolveValue,
        string? qualityName,
        SignalChangeCause cause)
    {
        SignalChange change;
        lock (_gate)
        {
            change = ApplyMutationLocked(signalId, resolveValue, qualityName, cause);
        }

        PublishChangeNotifications(change, scheduleAutoSave: true, raiseStatusChanged: true);
        return change;
    }

    private SignalChange ApplyMutationLocked(
        string signalId,
        Func<SignalState, SignalValue> resolveValue,
        string? qualityText,
        SignalChangeCause cause)
    {
        EnsureInitializedLocked();
        if (!_stateStoreRuntime!.TryGet(signalId, out SignalState current))
            throw new SignalNotFoundException(signalId);

        SignalValue value = resolveValue(current);
        SignalQualitySelection quality = string.IsNullOrWhiteSpace(qualityText)
            ? current.Quality
            : SignalQualitySelection.Parse(qualityText);
        DateTimeOffset now = Now();

        SignalChange change = _stateStoreRuntime.Apply(signalId, value, quality, now, cause);
        _changeVersion++;
        _lastChange = FormatChange(change);
        _lastChangeAt = change.ChangedAt;

        // State Store -> Change Event Dispatcher -> IEC 104 adapter (spontaneous send when a client is registered).
        _dispatcher!.Publish(change);
        return change;
    }

    private void PublishChangeNotifications(SignalChange change, bool scheduleAutoSave, bool raiseStatusChanged)
    {
        AddLog("Info", "signal_changed", FormatChange(change), change.State.Definition.SignalId);

        if (scheduleAutoSave)
            ScheduleAutoSave();

        Raise(SignalChanged, change, nameof(SignalChanged));

        if (raiseStatusChanged)
            RaiseStatusChanged();
    }

    private RuntimeBuildResult BuildRuntime(SimulatorConfig config, PersistedSimulatorState? persisted, DateTimeOffset now)
    {
        var warnings = new List<string>();
        var persistedById = new Dictionary<string, PersistedSignalState>(StringComparer.Ordinal);
        if (persisted is not null)
        {
            foreach (PersistedSignalState entry in persisted.Signals)
                persistedById[entry.SignalId] = entry;
        }

        var states = new List<SignalState>(config.Signals.Count);
        foreach (SimulatorSignalDefinition definition in config.Signals)
        {
            SignalValue value = definition.InitialValue;
            SignalQualitySelection quality = definition.InitialQuality;
            DateTimeOffset sourceTimestamp = now;
            DateTimeOffset lastChangedAt = now;
            DateTimeOffset lastUpdatedAt = now;

            if (persistedById.TryGetValue(definition.SignalId, out PersistedSignalState? saved))
            {
                try
                {
                    if (!SignalQualitySelection.TryParse(saved.Quality, out SignalQualitySelection savedQuality, out string? qualityError))
                        throw new SignalValidationException(qualityError ?? "Invalid persisted quality.");

                    value = SimulatorConfigValidator.NormalizeAndValidateValue(definition, saved.Value);
                    quality = savedQuality;
                    sourceTimestamp = TruncateToMilliseconds(saved.SourceTimestamp);
                    lastChangedAt = TruncateToMilliseconds(saved.LastChangedAt);
                    lastUpdatedAt = TruncateToMilliseconds(saved.LastUpdatedAt);
                }
                catch (SignalValidationException ex)
                {
                    warnings.Add($"Ignored persisted state for signal '{definition.SignalId}': {ex.Message}");
                }
            }

            states.Add(new SignalState(definition, value, quality, sourceTimestamp, lastChangedAt, lastUpdatedAt));
        }

        var store = new SignalStateStore(states);
        var points = new List<StationPoint>(config.Signals.Count);
        foreach (SimulatorSignalDefinition definition in config.Signals)
            points.Add(new StationPoint(SimulatorConfigValidator.ToPointConfiguration(definition), definition.Enabled));

        var server = new Iec104StationServer(points, _log, _timeProvider);
        server.ReplaceAll(states.Select(ToStationSignalValue));

        var dispatcher = new ChangeEventDispatcher(_log);
        IDisposable subscription = dispatcher.Subscribe(change => server.PublishChange(ToStationSignalValue(change.State)));

        return new RuntimeBuildResult(store, server, dispatcher, subscription, warnings);
    }

    private async Task SaveStateCoreAsync(bool onlyIfDirty, CancellationToken ct, bool allowDisposed = false)
    {
        await _saveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            long version;
            DateTimeOffset now;
            PersistedSimulatorState snapshot;
            SignalStateStore store;
            lock (_gate)
            {
                if (allowDisposed)
                {
                    if (!_initialized)
                        return;
                }
                else
                {
                    EnsureInitializedLocked();
                }

                if (onlyIfDirty && _changeVersion == _savedVersion)
                    return;

                store = _stateStoreRuntime!;
                version = _changeVersion;
                now = Now();
                var signals = new List<PersistedSignalState>(store.Count);
                foreach (SignalState state in store.Snapshot())
                {
                    signals.Add(new PersistedSignalState(
                        state.Definition.SignalId,
                        state.Value,
                        state.Quality.Name,
                        state.SourceTimestamp,
                        state.LastChangedAt,
                        state.LastUpdatedAt));
                }

                snapshot = new PersistedSimulatorState(SimulatorJsonSchema.CurrentStateVersion, now, signals);
            }

            try
            {
                await _stateStore.SaveAsync(_options.StatePath, snapshot, ct).ConfigureAwait(false);
            }
            catch (StorageException ex)
            {
                RecordError(
                    "state_save_failed",
                    $"Failed to save state to '{Path.GetFullPath(_options.StatePath)}': {ex.Message}",
                    ex);
                throw;
            }

            lock (_gate)
            {
                if (version > _savedVersion)
                    _savedVersion = version;
                _autoSaveFailureCount = 0;
                _autoSaveSuspended = false;
                _lastSaveAt = now;
            }

            Interlocked.Increment(ref _saveCount);
            AddLog(
                "Info",
                "state_saved",
                $"State saved to '{Path.GetFullPath(_options.StatePath)}' ({snapshot.Signals.Count} signals).",
                null);
            RaiseStatusChanged();
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void ScheduleAutoSave()
    {
        CancellationTokenSource cts;
        TimeSpan delay;
        lock (_gate)
        {
            if (!_initialized || _disposed)
                return;

            // Coalesce a burst of changes into the one pending timer: the first change opens the window and every
            // change made before it fires is included in that single write. Continuous changes (scenario ticks)
            // therefore cannot starve persistence, because the timer is not pushed back forever.
            if (_autoSaveCts is not null || _autoSaveSuspended)
                return;

            cts = new CancellationTokenSource();
            _autoSaveCts = cts;
            delay = _options.AutoSaveDelay < TimeSpan.Zero ? TimeSpan.Zero : _options.AutoSaveDelay;
        }

        _ = AutoSaveAfterDelayAsync(cts, delay);
    }

    private async Task AutoSaveAfterDelayAsync(CancellationTokenSource cts, TimeSpan delay)
    {
        bool storageFailed = false;
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _timeProvider, cts.Token).ConfigureAwait(false);

            if (!cts.IsCancellationRequested)
                await SaveStateCoreAsync(onlyIfDirty: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown cancelled the pending timer; Dispose flushes dirty state itself.
        }
        catch (StorageException)
        {
            // Already recorded in LastError and the bounded log by SaveStateCoreAsync.
            storageFailed = true;
        }
        catch (ObjectDisposedException)
        {
            // Shutdown raced with a completed timer.
        }
        catch (InvalidOperationException)
        {
            // Shutdown raced with an uninitialized/disposed runtime.
        }
        finally
        {
            bool reschedule;
            bool suspendedNow = false;
            lock (_gate)
            {
                if (storageFailed)
                {
                    _autoSaveFailureCount++;
                    if (_autoSaveFailureCount >= MaxConsecutiveAutoSaveFailures && !_autoSaveSuspended)
                    {
                        _autoSaveSuspended = true;
                        suspendedNow = true;
                    }
                }

                if (ReferenceEquals(_autoSaveCts, cts))
                    _autoSaveCts = null;
                reschedule = _initialized && !_disposed && !_autoSaveSuspended && _changeVersion != _savedVersion;
            }

            cts.Dispose();

            if (suspendedNow)
            {
                AddLog(
                    "Warning",
                    "auto_save_suspended",
                    $"Auto-save paused after {MaxConsecutiveAutoSaveFailures} consecutive storage failures; use Save to retry.",
                    null);
            }

            if (reschedule)
                ScheduleAutoSave();
        }
    }

    private bool StartServerCore()
    {
        Iec104StationServer? server;
        SimulatorConfig? config;
        bool alreadyRunning;
        lock (_gate)
        {
            EnsureInitializedLocked();
            if (_disposed)
                throw new ObjectDisposedException(nameof(SimulatorApplicationService));

            alreadyRunning = _running;
            server = _stationServer;
            config = _config;
        }

        if (alreadyRunning)
            return true;

        try
        {
            server!.Start(config!.BindAddress, config.TcpPort);
        }
        catch (Exception ex)
        {
            RecordError(
                "server_start_failed",
                $"Failed to start IEC 104 server on {config!.BindAddress}:{config.TcpPort}: {ex.Message}",
                ex);
            return false;
        }

        lock (_gate)
        {
            _running = true;
            if (_config?.Scenario.Enabled == true)
                StartScenarioLocked();
        }

        AddLog(
            "Info",
            "server_started",
            $"IEC 104 server listening on {config!.BindAddress}:{config.TcpPort} with {config.Signals.Count(s => s.Enabled)} enabled signals.",
            null);

        bool nonLoopback = !IPAddress.TryParse(config.BindAddress, out IPAddress? bindAddress) || !IPAddress.IsLoopback(bindAddress);
        if (nonLoopback)
        {
            string warning =
                $"IEC 104 server is bound to non-loopback address {config.BindAddress}:{config.TcpPort}; phase 0 has no TLS or authentication, use an isolated lab network only.";
            lock (_gate)
            {
                if (_lastError is null)
                    _lastError = warning;
            }

            AddLog("Warning", "non_loopback_bind", warning, null);
        }

        RaiseStatusChanged();
        return true;
    }

    private async Task StopServerCoreAsync()
    {
        await CancelScenarioAsync().ConfigureAwait(false);

        bool wasRunning;
        Iec104StationServer? server;
        SimulatorConfig? config;
        lock (_gate)
        {
            wasRunning = _running;
            _running = false;
            server = _stationServer;
            config = _config;
        }

        if (server is null)
            return;

        if (wasRunning || server.IsRunning)
            server.Stop();

        if (wasRunning)
        {
            AddLog("Info", "server_stopped", $"IEC 104 server stopped ({config?.BindAddress}:{config?.TcpPort}).", null);
            RaiseStatusChanged();
        }
    }

    private void StartScenarioLocked()
    {
        SimulatorScenarioOptions? scenario = _config?.Scenario;
        if (scenario is null || !scenario.Enabled)
            return;

        var cts = new CancellationTokenSource();
        _scenarioCts = cts;
        TimeSpan interval = TimeSpan.FromMilliseconds(scenario.IntervalMs);
        _scenarioTask = Task.Run(() => RunScenarioAsync(interval, cts));
    }

    private async Task RunScenarioAsync(TimeSpan interval, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            using var timer = new PeriodicTimer(interval, _timeProvider);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    TickScenario();
                }
                catch (Exception ex)
                {
                    _log.Error("scenario_tick_failed", ex, new Dictionary<string, object?>
                    {
                        ["error_type"] = ex.GetType().Name,
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Timer/CTS disposed during shutdown.
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void TickScenario()
    {
        var changes = new List<SignalChange>();
        lock (_gate)
        {
            if (!_running || !_initialized || _stateStoreRuntime is null)
                return;

            foreach (SignalState state in _stateStoreRuntime.Snapshot())
            {
                SimulatorSignalDefinition definition = state.Definition;
                if (!definition.Enabled)
                    continue;

                SignalValue next;
                if (definition.Kind == SignalKind.Digital)
                {
                    next = SignalValue.FromDigital(!state.Value.Digital);
                }
                else
                {
                    double min = definition.MinValue ?? 0d;
                    double max = definition.MaxValue ?? double.MaxValue;
                    double candidate = state.Value.Analog + 1d;
                    if (candidate > max)
                        candidate = min;
                    next = SignalValue.FromAnalog(candidate);
                }

                try
                {
                    // Keep the current quality; the scenario only sweeps process values.
                    changes.Add(ApplyMutationLocked(definition.SignalId, _ => next, qualityText: null, SignalChangeCause.Scenario));
                }
                catch (SignalValidationException)
                {
                    // Disabled or no longer valid value: skip this signal for this tick.
                }
                catch (SignalNotFoundException)
                {
                    // Configuration changed while iterating.
                }
            }
        }

        if (changes.Count == 0)
            return;

        foreach (SignalChange change in changes)
            PublishChangeNotifications(change, scheduleAutoSave: false, raiseStatusChanged: false);

        ScheduleAutoSave();
        RaiseStatusChanged();
    }

    private async Task CancelScenarioAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_gate)
        {
            cts = _scenarioCts;
            task = _scenarioTask;
            _scenarioCts = null;
            _scenarioTask = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Loop already finished.
            }
        }

        if (task is not null && !task.IsCompleted)
        {
            try
            {
                await Task.WhenAny(task, Task.Delay(ScenarioStopTimeout)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Cancellation exceptions are handled inside RunScenarioAsync.
            }
        }
    }

    private void RecordError(string eventName, string message, Exception? ex = null)
    {
        lock (_gate)
            _lastError = message;

        AddLog("Error", eventName, message, null, ex);
        RaiseStatusChanged();
    }

    private void AddLog(string level, string eventName, string message, string? signalId, Exception? ex = null)
    {
        var entry = new SimulatorLogEntry(Now(), level, message, signalId);
        lock (_logGate)
        {
            _entries.Add(entry);
            int capacity = Math.Max(1, _options.EventLogCapacity);
            while (_entries.Count > capacity)
                _entries.RemoveAt(0);
        }

        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["message"] = message,
        };
        if (signalId is not null)
            fields["signal_id"] = signalId;

        if (level == "Error")
            _log.Error(eventName, ex, fields);
        else if (level == "Warning")
            _log.Warn(eventName, fields);
        else
            _log.Info(eventName, fields);

        Raise(LogEntryAdded, entry, nameof(LogEntryAdded));
    }

    private void EnsureInitializedLocked()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(SimulatorApplicationService));
        if (!_initialized)
            throw new InvalidOperationException("The simulator is not initialized.");
    }

    private DateTimeOffset Now()
        => DateTimeOffset.FromUnixTimeMilliseconds(_timeProvider.GetUtcNow().ToUnixTimeMilliseconds());

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset timestamp)
        => DateTimeOffset.FromUnixTimeMilliseconds(timestamp.ToUnixTimeMilliseconds());

    private static StationSignalValue ToStationSignalValue(SignalState state)
        => new(
            SimulatorConfigValidator.ToPointConfiguration(state.Definition),
            state.Value,
            state.Quality.Flags,
            state.SourceTimestamp);

    private static string FormatChange(SignalChange change)
    {
        string value = FormatDisplayValue(change.State.Value);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{change.State.Definition.SignalId}: {FormatDisplayValue(change.PreviousValue)} -> {value} [{change.State.Quality.Name}] ({change.Cause})");
    }

    private static string FormatDisplayValue(SignalValue value)
        => value.Type == ValueType.Digital ? DigitalDisplay.Format(value.Digital) : value.ToDisplayString();

    private void RaiseStatusChanged() => Raise(StatusChanged, nameof(StatusChanged));

    private void Raise(Action? handler, string eventName)
    {
        if (handler is null)
            return;

        foreach (Action subscriber in handler.GetInvocationList())
        {
            try
            {
                subscriber();
            }
            catch (Exception ex)
            {
                LogEventFailure(eventName, ex);
            }
        }
    }

    private void Raise<T>(Action<T>? handler, T argument, string eventName)
    {
        if (handler is null)
            return;

        foreach (Action<T> subscriber in handler.GetInvocationList())
        {
            try
            {
                subscriber(argument);
            }
            catch (Exception ex)
            {
                LogEventFailure(eventName, ex);
            }
        }
    }

    private void LogEventFailure(string eventName, Exception ex)
    {
        _log.Error("event_handler_failed", ex, new Dictionary<string, object?>
        {
            ["event"] = eventName,
            ["error_type"] = ex.GetType().Name,
        });
    }

    private sealed record RuntimeBuildResult(
        SignalStateStore Store,
        Iec104StationServer Server,
        ChangeEventDispatcher Dispatcher,
        IDisposable Subscription,
        IReadOnlyList<string> Warnings);
}
