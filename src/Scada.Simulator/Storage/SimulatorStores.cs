using Scada.Simulator.Domain;

namespace Scada.Simulator.Storage;

/// <summary>Result of loading the configuration file (null when neither the config nor a backup exists).</summary>
public sealed record ConfigLoadResult(SimulatorConfig Config, bool RecoveredFromBackup, string? Warning);

/// <summary>Loads and saves simulator.config.json. Saving here is only used for the first-run default file.</summary>
public sealed class SimulatorConfigStore
{
    private readonly AtomicJsonFileStore _files;

    public SimulatorConfigStore(AtomicJsonFileStore? files = null)
    {
        _files = files ?? new AtomicJsonFileStore();
    }

    /// <summary>Loads and validates the config; throws <see cref="SimulatorConfigurationException"/> when it exists but is invalid.</summary>
    public async Task<ConfigLoadResult?> LoadAsync(string path, CancellationToken ct = default)
    {
        AtomicReadResult read = await _files.ReadWithBackupAsync(
            path,
            json => SimulatorConfigJson.TryParse(json, out _, out string? error) ? null : error,
            ct).ConfigureAwait(false);

        if (read.Status == AtomicReadStatus.NotFound)
        {
            if (read.Error is not null)
                throw new SimulatorConfigurationException($"Configuration file '{path}' is invalid: {read.Error}");
            return null;
        }

        if (!SimulatorConfigJson.TryParse(read.Text!, out SimulatorConfig? config, out string? error) || config is null)
            throw new SimulatorConfigurationException($"Configuration file '{path}' is invalid: {error}");

        return new ConfigLoadResult(config, read.Status == AtomicReadStatus.Backup, read.Status == AtomicReadStatus.Backup ? read.Error : null);
    }

    public Task SaveAsync(string path, SimulatorConfig config, CancellationToken ct = default)
        => _files.WriteAsync(path, SimulatorConfigJson.Write(config), keepBackup: true, ct);
}

/// <summary>Loads and saves simulator.state.json. Never touches the configuration file.</summary>
public sealed class SimulatorStateStore
{
    private readonly AtomicJsonFileStore _files;

    public SimulatorStateStore(AtomicJsonFileStore? files = null)
    {
        _files = files ?? new AtomicJsonFileStore();
    }

    /// <summary>
    /// Loads the last state. Missing files and corrupt files (main and backup) produce a null State plus a warning;
    /// only IO/permission failures throw <see cref="StorageException"/>.
    /// </summary>
    public async Task<StateLoadResult> LoadAsync(string path, CancellationToken ct = default)
    {
        AtomicReadResult read = await _files.ReadWithBackupAsync(
            path,
            json => SimulatorStateJson.TryParse(json, out _, out string? error) ? null : error,
            ct).ConfigureAwait(false);

        if (read.Status == AtomicReadStatus.NotFound)
            return new StateLoadResult(null, false, read.Error);

        if (!SimulatorStateJson.TryParse(read.Text!, out PersistedSimulatorState? state, out string? error) || state is null)
            return new StateLoadResult(null, false, error ?? read.Error);

        return new StateLoadResult(
            state,
            read.Status == AtomicReadStatus.Backup,
            read.Status == AtomicReadStatus.Backup ? read.Error : null);
    }

    public Task SaveAsync(string path, PersistedSimulatorState state, CancellationToken ct = default)
        => _files.WriteAsync(path, SimulatorStateJson.Write(state), keepBackup: true, ct);
}
