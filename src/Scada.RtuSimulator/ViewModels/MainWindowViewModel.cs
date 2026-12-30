using System.Collections.ObjectModel;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;

namespace Scada.RtuSimulator.ViewModels;

/// <summary>One line of the bounded in-memory change/error log shown in the simulator GUI.</summary>
public sealed class LogEntryRowViewModel
{
    public LogEntryRowViewModel(SimulatorLogEntry entry)
    {
        TimestampText = SignalRowViewModel.FormatTimestamp(entry.Timestamp);
        Level = entry.Level;
        Message = entry.Message;
        SignalId = entry.SignalId ?? string.Empty;
    }

    public string TimestampText { get; }

    public string Level { get; }

    public string Message { get; }

    public string SignalId { get; }

    public string DisplayText => $"{TimestampText} [{Level}] {Message}";
}

/// <summary>
/// ViewModel of the single simulator window. Uses only BCL types (plus the simulator application service) so it can
/// be unit-tested without Avalonia; service events are marshalled through the injected dispatch delegate.
/// The GUI never opens sockets or builds IEC 104 packets: every action goes through <see cref="SimulatorApplicationService"/>.
/// </summary>
public sealed class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private const int MaxLogRows = 200;

    private readonly SimulatorApplicationService _service;
    private readonly Action<Action> _dispatch;
    private SignalRowViewModel? _selectedSignal;
    private bool _suppressEditorLoad;
    private bool _disposed;
    private bool _isInitialized;
    private bool _isRunning;
    private string _searchText = string.Empty;
    private string _kindFilter = "All";
    private string _selectedDigitalOption = DigitalDisplay.FalseText;
    private string _analogInput = string.Empty;
    private string _selectedQuality = SignalQualitySelection.Good.Name;
    private string _validationMessage = string.Empty;
    private string _runningText = "Stopped";
    private string _tcpPortText = "2404";
    private string _iec104StateText = "IEC 104: Stopped";
    private string _connectedClientsText = "0";
    private string _activeSignalsText = "0";
    private string _digitalCountText = "0";
    private string _analogCountText = "0";
    private string _lastErrorText = "None";
    private string _lastChangeText = "None";
    private string _lastSaveText = "Not saved yet";
    private string _configPathText = string.Empty;
    private string _statePathText = string.Empty;
    private string _simulatorNameText = string.Empty;
    private string _signalSummaryText = "0 signals";
    private string _filteredCountText = "0 / 0 signals shown";
    private string _interrogationCountText = "0";

    public MainWindowViewModel(SimulatorApplicationService service, Action<Action>? dispatch = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dispatch = dispatch ?? (action => action());

        DigitalOptions = [DigitalDisplay.FalseText, DigitalDisplay.TrueText];
        KindFilterOptions = ["All", "Digital", "Analog"];
        foreach (SignalQualitySelection preset in SignalQualitySelection.Presets)
            QualityOptions.Add(preset.Name);

        StartCommand = new AsyncRelayCommand(StartServerAsync, () => _isInitialized && !_isRunning);
        StopCommand = new AsyncRelayCommand(StopServerAsync, () => _isInitialized && _isRunning);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => _isInitialized);
        ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => _isInitialized);
        ResetCommand = new AsyncRelayCommand(ResetSelectedAsync, () => _isInitialized && SelectedSignal is not null);
        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => _isInitialized && SelectedSignal is not null);

        _service.StatusChanged += OnServiceStatusChanged;
        _service.SignalChanged += OnServiceSignalChanged;
        _service.LogEntryAdded += OnServiceLogEntryAdded;
        _service.SignalsReplaced += OnServiceSignalsReplaced;
    }

    public ObservableCollection<SignalRowViewModel> Signals { get; } = [];

    public ObservableCollection<SignalRowViewModel> FilteredSignals { get; } = [];

    public ObservableCollection<string> QualityOptions { get; } = [];

    public ObservableCollection<string> DigitalOptions { get; }

    public ObservableCollection<string> KindFilterOptions { get; }

    public ObservableCollection<LogEntryRowViewModel> LogEntries { get; } = [];

    public AsyncRelayCommand StartCommand { get; }

    public AsyncRelayCommand StopCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand ReloadCommand { get; }

    public AsyncRelayCommand ResetCommand { get; }

    public AsyncRelayCommand ApplyCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
                ApplyFilter();
        }
    }

    public string KindFilter
    {
        get => _kindFilter;
        set
        {
            if (SetProperty(ref _kindFilter, string.IsNullOrWhiteSpace(value) ? "All" : value))
                ApplyFilter();
        }
    }

    public SignalRowViewModel? SelectedSignal
    {
        get => _selectedSignal;
        set
        {
            if (ReferenceEquals(_selectedSignal, value))
                return;

            _selectedSignal = value;
            OnPropertyChanged();
            RaiseSelectionDependentProperties();
            if (!_suppressEditorLoad)
                LoadEditors(value);
        }
    }

    public bool HasSelection => SelectedSignal is not null;

    public bool IsDigitalSelected => SelectedSignal?.IsDigital == true;

    public bool IsAnalogSelected => SelectedSignal?.IsAnalog == true;

    public string SelectedDigitalOption
    {
        get => _selectedDigitalOption;
        set => SetProperty(ref _selectedDigitalOption, value ?? DigitalDisplay.FalseText);
    }

    public string AnalogInput
    {
        get => _analogInput;
        set => SetProperty(ref _analogInput, value ?? string.Empty);
    }

    public string SelectedQuality
    {
        get => _selectedQuality;
        set => SetProperty(ref _selectedQuality, value ?? SignalQualitySelection.Good.Name);
    }

    public string ValidationMessage
    {
        get => _validationMessage;
        private set
        {
            if (SetProperty(ref _validationMessage, value ?? string.Empty))
                OnPropertyChanged(nameof(HasValidationMessage));
        }
    }

    public bool HasValidationMessage => !string.IsNullOrWhiteSpace(ValidationMessage);

    public bool IsInitialized
    {
        get => _isInitialized;
        private set
        {
            if (SetProperty(ref _isInitialized, value))
                RaiseCommandStates();
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
                RaiseCommandStates();
        }
    }

    public string RunningText
    {
        get => _runningText;
        private set => SetProperty(ref _runningText, value);
    }

    public string TcpPortText
    {
        get => _tcpPortText;
        private set => SetProperty(ref _tcpPortText, value);
    }

    public string Iec104StateText
    {
        get => _iec104StateText;
        private set => SetProperty(ref _iec104StateText, value);
    }

    public string ConnectedClientsText
    {
        get => _connectedClientsText;
        private set => SetProperty(ref _connectedClientsText, value);
    }

    public string ActiveSignalsText
    {
        get => _activeSignalsText;
        private set => SetProperty(ref _activeSignalsText, value);
    }

    public string DigitalCountText
    {
        get => _digitalCountText;
        private set => SetProperty(ref _digitalCountText, value);
    }

    public string AnalogCountText
    {
        get => _analogCountText;
        private set => SetProperty(ref _analogCountText, value);
    }

    public string LastErrorText
    {
        get => _lastErrorText;
        private set => SetProperty(ref _lastErrorText, value);
    }

    public string LastChangeText
    {
        get => _lastChangeText;
        private set => SetProperty(ref _lastChangeText, value);
    }

    public string LastSaveText
    {
        get => _lastSaveText;
        private set => SetProperty(ref _lastSaveText, value);
    }

    public string ConfigPathText
    {
        get => _configPathText;
        private set => SetProperty(ref _configPathText, value);
    }

    public string StatePathText
    {
        get => _statePathText;
        private set => SetProperty(ref _statePathText, value);
    }

    public string SimulatorNameText
    {
        get => _simulatorNameText;
        private set => SetProperty(ref _simulatorNameText, value);
    }

    public string SignalSummaryText
    {
        get => _signalSummaryText;
        private set => SetProperty(ref _signalSummaryText, value);
    }

    public string FilteredCountText
    {
        get => _filteredCountText;
        private set => SetProperty(ref _filteredCountText, value);
    }

    public string InterrogationCountText
    {
        get => _interrogationCountText;
        private set => SetProperty(ref _interrogationCountText, value);
    }

    /// <summary>Loads config/state through the application service, starts the server and fills the view.</summary>
    public async Task InitializeAsync()
    {
        ValidationMessage = string.Empty;
        try
        {
            await _service.InitializeAsync(autoStart: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }

        if (_disposed)
            return;

        RebuildSignals();
        SyncLogFromService();
        RefreshStatus();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _service.StatusChanged -= OnServiceStatusChanged;
        _service.SignalChanged -= OnServiceSignalChanged;
        _service.LogEntryAdded -= OnServiceLogEntryAdded;
        _service.SignalsReplaced -= OnServiceSignalsReplaced;
        await _service.DisposeAsync().ConfigureAwait(false);
    }

    private void OnServiceStatusChanged() => PostToUi(RefreshStatus);

    private void OnServiceSignalsReplaced() => PostToUi(RebuildSignals);

    private void OnServiceSignalChanged(SignalChange change) => PostToUi(() => ApplySignalChange(change));

    private void OnServiceLogEntryAdded(SimulatorLogEntry entry) => PostToUi(() => AddLogRow(entry));

    private void PostToUi(Action action)
    {
        if (_disposed)
            return;

        _dispatch(() =>
        {
            if (!_disposed)
                action();
        });
    }

    private void ApplySignalChange(SignalChange change)
    {
        string signalId = change.State.Definition.SignalId;
        SignalRowViewModel? row = Signals.FirstOrDefault(r => string.Equals(r.SignalId, signalId, StringComparison.Ordinal));
        if (row is not null)
        {
            bool isSelected = ReferenceEquals(SelectedSignal, row);
            // Background changes (for example scenario ticks) must not erase user input in progress.
            bool editorDirty = isSelected && (row.IsDigital
                ? !string.Equals(SelectedDigitalOption, row.State.Value.Digital ? DigitalDisplay.TrueText : DigitalDisplay.FalseText, StringComparison.Ordinal)
                : !string.Equals(AnalogInput, row.AnalogInputText, StringComparison.Ordinal));
            editorDirty |= isSelected && !string.Equals(SelectedQuality, row.QualityName, StringComparison.Ordinal);
            row.Update(change.State);
            if (isSelected && !editorDirty)
                LoadEditors(row);
        }

        ApplyFilter();
        RefreshStatus();
    }

    private void RebuildSignals()
    {
        string? selectedId = SelectedSignal?.SignalId;
        Signals.Clear();
        foreach (SignalState state in _service.GetSignals())
            Signals.Add(new SignalRowViewModel(state));

        _suppressEditorLoad = true;
        _selectedSignal = null;
        OnPropertyChanged(nameof(SelectedSignal));
        _suppressEditorLoad = false;
        RaiseSelectionDependentProperties();

        ApplyFilter();

        // Only pick a row that is visible under the current search/kind filter so the editor never targets a hidden signal.
        SignalRowViewModel? target = selectedId is null
            ? null
            : FilteredSignals.FirstOrDefault(r => string.Equals(r.SignalId, selectedId, StringComparison.Ordinal));
        target ??= FilteredSignals.FirstOrDefault();
        SelectedSignal = target;
        RefreshStatus();
    }

    private void ApplyFilter()
    {
        SignalRowViewModel? previousSelection = _selectedSignal;
        var matches = new List<SignalRowViewModel>();
        foreach (SignalRowViewModel row in Signals)
        {
            if (row.Matches(SearchText, KindFilter))
                matches.Add(row);
        }

        FilteredSignals.Clear();
        foreach (SignalRowViewModel row in matches)
            FilteredSignals.Add(row);

        FilteredCountText = $"{matches.Count} / {Signals.Count} signals shown";

        if (previousSelection is not null && matches.Contains(previousSelection))
        {
            // Re-select the same row after Clear() without reloading the editor inputs.
            _suppressEditorLoad = true;
            _selectedSignal = null;
            OnPropertyChanged(nameof(SelectedSignal));
            _selectedSignal = previousSelection;
            OnPropertyChanged(nameof(SelectedSignal));
            _suppressEditorLoad = false;
            RaiseSelectionDependentProperties();
        }
        else if (previousSelection is not null)
        {
            SelectedSignal = null;
        }
        else if (matches.Count > 0)
        {
            // The previous filter had no matches (no selection): select the first row of the new result set.
            SelectedSignal = matches[0];
        }
    }

    private void LoadEditors(SignalRowViewModel? row)
    {
        ValidationMessage = string.Empty;
        if (row is null)
        {
            SelectedDigitalOption = DigitalDisplay.FalseText;
            AnalogInput = string.Empty;
            return;
        }

        EnsureQualityOption(row.QualityName);
        SelectedDigitalOption = row.State.Value.Digital ? DigitalDisplay.TrueText : DigitalDisplay.FalseText;
        AnalogInput = row.AnalogInputText;
        SelectedQuality = row.QualityName;
    }

    private void EnsureQualityOption(string qualityName)
    {
        if (!QualityOptions.Contains(qualityName))
            QualityOptions.Add(qualityName);
    }

    private void RefreshStatus()
    {
        SimulatorStatus status = _service.GetStatus();
        IsInitialized = status.IsInitialized;
        IsRunning = status.IsRunning;
        SimulatorNameText = string.IsNullOrEmpty(status.SimulatorName) ? "(not configured)" : status.SimulatorName;
        RunningText = status.IsRunning ? "Running" : "Stopped";
        TcpPortText = status.TcpPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Iec104StateText = status.IsRunning
            ? $"IEC 104: Listening on {status.BindAddress}:{status.TcpPort}"
            : "IEC 104: Stopped";
        ConnectedClientsText = status.ConnectedClients.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ActiveSignalsText = status.ActiveSignalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        DigitalCountText = status.DigitalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AnalogCountText = status.AnalogCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        LastErrorText = status.LastError ?? "None";
        LastChangeText = status.LastChange ?? "None";
        LastSaveText = status.LastSaveAt is DateTimeOffset savedAt
            ? SignalRowViewModel.FormatTimestamp(savedAt)
            : "Not saved yet";
        ConfigPathText = status.ConfigPath;
        StatePathText = status.StatePath;
        SignalSummaryText =
            $"{status.TotalSignalCount} signals | {status.ActiveSignalCount} active | {status.DigitalCount} digital | {status.AnalogCount} analog";
        InterrogationCountText = status.InterrogationCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        RaiseCommandStates();
    }

    private void SyncLogFromService()
    {
        LogEntries.Clear();
        foreach (SimulatorLogEntry entry in _service.GetLogEntries())
            LogEntries.Add(new LogEntryRowViewModel(entry));

        while (LogEntries.Count > MaxLogRows)
            LogEntries.RemoveAt(0);
    }

    private void AddLogRow(SimulatorLogEntry entry)
    {
        LogEntries.Add(new LogEntryRowViewModel(entry));
        while (LogEntries.Count > MaxLogRows)
            LogEntries.RemoveAt(0);
    }

    private void RefreshRowFromService(string signalId)
    {
        foreach (SignalState state in _service.GetSignals())
        {
            if (!string.Equals(state.Definition.SignalId, signalId, StringComparison.Ordinal))
                continue;

            SignalRowViewModel? row = Signals.FirstOrDefault(r => string.Equals(r.SignalId, signalId, StringComparison.Ordinal));
            if (row is not null)
            {
                row.Update(state);
                if (ReferenceEquals(SelectedSignal, row))
                    LoadEditors(row);
            }

            break;
        }

        ApplyFilter();
        RefreshStatus();
    }

    private async Task StartServerAsync()
    {
        try
        {
            bool started = await _service.StartServerAsync().ConfigureAwait(true);
            ValidationMessage = started ? string.Empty : _service.GetStatus().LastError ?? "Failed to start the IEC 104 server.";
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }

        RefreshStatus();
    }

    private async Task StopServerAsync()
    {
        try
        {
            await _service.StopServerAsync().ConfigureAwait(true);
            ValidationMessage = string.Empty;
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }

        RefreshStatus();
    }

    private Task ApplyAsync()
    {
        SignalRowViewModel? row = SelectedSignal;
        if (row is null)
            return Task.CompletedTask;

        ValidationMessage = string.Empty;
        try
        {
            if (row.IsDigital)
            {
                if (!DigitalDisplay.TryParse(SelectedDigitalOption, out bool digital))
                    throw new SignalValidationException($"Value '{SelectedDigitalOption}' is not a valid digital state.");

                _service.Apply(row.SignalId, digital, null, SelectedQuality);
            }
            else
            {
                _service.Apply(row.SignalId, null, AnalogInput, SelectedQuality);
            }
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
            return Task.CompletedTask;
        }

        RefreshRowFromService(row.SignalId);
        return Task.CompletedTask;
    }

    private async Task ResetSelectedAsync()
    {
        SignalRowViewModel? row = SelectedSignal;
        if (row is null)
            return;

        ValidationMessage = string.Empty;
        try
        {
            await _service.ResetSignalAsync(row.SignalId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
            return;
        }

        RefreshRowFromService(row.SignalId);
    }

    private async Task SaveAsync()
    {
        ValidationMessage = string.Empty;
        try
        {
            await _service.SaveStateAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }

        RefreshStatus();
    }

    private async Task ReloadAsync()
    {
        ValidationMessage = string.Empty;
        try
        {
            bool running = await _service.ReloadAsync().ConfigureAwait(true);
            RebuildSignals();
            if (!running)
                ValidationMessage = _service.GetStatus().LastError ?? "Reloaded, but the IEC 104 server could not be restarted.";
        }
        catch (Exception ex)
        {
            ValidationMessage = ex.Message;
        }

        RefreshStatus();
    }

    private void RaiseSelectionDependentProperties()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsDigitalSelected));
        OnPropertyChanged(nameof(IsAnalogSelected));
        RaiseCommandStates();
    }

    private void RaiseCommandStates()
    {
        StartCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
        SaveCommand.RaiseCanExecuteChanged();
        ReloadCommand.RaiseCanExecuteChanged();
        ResetCommand.RaiseCanExecuteChanged();
        ApplyCommand.RaiseCanExecuteChanged();
    }
}
