using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Scada.RtuSimulator.ViewModels;
using Xunit;

namespace Scada.Simulator.Gui.Tests;

/// <summary>BCL-only ViewModel tests (no Avalonia window needed): status, editing, validation, commands, log.</summary>
public class ViewModelTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    private static SimulatorApplicationService CreateService(
        string configPath,
        string statePath,
        TimeSpan? autoSaveDelay = null)
        => new(new SimulatorServiceOptions
        {
            ConfigPath = configPath,
            StatePath = statePath,
            AutoSaveDelay = autoSaveDelay ?? TimeSpan.FromSeconds(30),
        });

    private static async Task RunCommandAsync(AsyncRelayCommand command, Func<bool> completed, string because)
    {
        Assert.True(command.CanExecute(null), $"Command cannot execute: {because}");
        command.Execute(null);
        await TestWait.UntilAsync(() => completed() && !command.IsRunning, WaitTimeout, because);
    }

    private static async Task<(MainWindowViewModel Vm, SimulatorApplicationService Service)> CreateInitializedVmAsync(
        GuiEnv env)
    {
        var service = CreateService(env.ConfigPath, env.StatePath);
        var vm = new MainWindowViewModel(service);
        await vm.InitializeAsync();
        return (vm, service);
    }

    [Fact]
    public async Task Initialize_ShowsStatusCountsPathsAndSignalRows()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-init", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        Assert.True(vm.IsInitialized);
        Assert.True(vm.IsRunning);
        Assert.Equal("Running", vm.RunningText);
        Assert.Equal(port.ToString(System.Globalization.CultureInfo.InvariantCulture), vm.TcpPortText);
        Assert.Contains($"Listening on 127.0.0.1:{port}", vm.Iec104StateText);
        Assert.Equal("0", vm.ConnectedClientsText);
        Assert.Equal("2", vm.ActiveSignalsText);
        Assert.Equal("1", vm.DigitalCountText);
        Assert.Equal("1", vm.AnalogCountText);
        Assert.Equal("GUI-Test-Simulator", vm.SimulatorNameText);
        Assert.Contains("2 signals | 2 active | 1 digital | 1 analog", vm.SignalSummaryText);
        Assert.Equal("None", vm.LastErrorText);
        Assert.Equal("None", vm.LastChangeText);
        Assert.Equal("Not saved yet", vm.LastSaveText);
        Assert.Equal(env.ConfigPath, vm.ConfigPathText);
        Assert.Equal(env.StatePath, vm.StatePathText);
        Assert.Empty(vm.ValidationMessage);
        Assert.False(vm.HasValidationMessage);

        Assert.Equal(2, vm.Signals.Count);
        Assert.Equal(2, vm.FilteredSignals.Count);
        Assert.Equal("2 / 2 signals shown", vm.FilteredCountText);
        SignalRowViewModel digital = vm.Signals.Single(r => r.SignalId == "RTU-001.FEEDER-01.BREAKER.STATUS");
        SignalRowViewModel analog = vm.Signals.Single(r => r.SignalId == "RTU-001.FEEDER-01.CURRENT_A");

        Assert.True(digital.IsDigital);
        Assert.Equal("OPEN (False)", digital.ValueText);
        Assert.Equal("Good", digital.QualityName);
        Assert.Equal("Enabled", digital.EnabledText);
        Assert.Equal(1, digital.CommonAddress);
        Assert.Equal(1001, digital.Ioa);
        Assert.Equal(30, digital.TypeId);
        Assert.Equal("Digital", digital.KindText);
        Assert.Equal("Digital 1001", digital.DisplayName);

        Assert.True(analog.IsAnalog);
        Assert.Equal("12.50", analog.ValueText);
        Assert.Equal("12.50", analog.AnalogInputText);
        Assert.Equal(2001, analog.Ioa);
        Assert.Equal(36, analog.TypeId);
        Assert.Equal("Analog", analog.KindText);

        // First row is selected automatically; its editors are loaded.
        Assert.Same(digital, vm.SelectedSignal);
        Assert.True(vm.HasSelection);
        Assert.True(vm.IsDigitalSelected);
        Assert.False(vm.IsAnalogSelected);
        Assert.Equal(DigitalDisplay.FalseText, vm.SelectedDigitalOption);
        Assert.Equal("Good", vm.SelectedQuality);
        Assert.True(vm.ApplyCommand.CanExecute(null));
        Assert.True(vm.ResetCommand.CanExecute(null));
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.True(vm.StopCommand.CanExecute(null));
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.ReloadCommand.CanExecute(null));

        Assert.Equal(7, vm.QualityOptions.Count);
        Assert.Contains("Good", vm.QualityOptions);
        Assert.Contains("CommunicationLost", vm.QualityOptions);
        Assert.Contains("OutOfRange", vm.QualityOptions);
        Assert.Equal([DigitalDisplay.FalseText, DigitalDisplay.TrueText], vm.DigitalOptions);
        Assert.Equal(["All", "Digital", "Analog"], vm.KindFilterOptions);

        Assert.NotEmpty(vm.LogEntries);
        Assert.Contains(vm.LogEntries, e => e.DisplayText.Contains("simulator_initialized", StringComparison.Ordinal) || e.DisplayText.Contains("initialized", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectingSignal_LoadsItsDetailsAndEditorValues()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-select", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel analog = vm.Signals.Single(r => r.IsAnalog);
        vm.SelectedSignal = analog;

        Assert.True(vm.IsAnalogSelected);
        Assert.False(vm.IsDigitalSelected);
        Assert.Equal("12.50", vm.AnalogInput);
        Assert.Equal("Good", vm.SelectedQuality);

        SignalRowViewModel digital = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedSignal = digital;
        Assert.True(vm.IsDigitalSelected);
        Assert.False(vm.IsAnalogSelected);
        Assert.Equal(DigitalDisplay.FalseText, vm.SelectedDigitalOption);
    }

    [Fact]
    public async Task ApplyDigital_ChangesValueAndQuality_AndUpdatesLastChangeAndLog()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-digital", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel digital = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedSignal = digital;
        vm.SelectedDigitalOption = DigitalDisplay.TrueText;
        vm.SelectedQuality = "CommunicationLost";

        await RunCommandAsync(vm.ApplyCommand, () => digital.ValueText == "CLOSED (True)", "digital apply did not update the row");

        Assert.Equal("CLOSED (True)", digital.ValueText);
        Assert.Equal("CommunicationLost", digital.QualityName);
        Assert.False(vm.HasValidationMessage);
        Assert.True(service.GetSignals().Single(s => s.Definition.SignalId == digital.SignalId).Value.Digital);
        Assert.Equal("CommunicationLost", service.GetSignals().Single(s => s.Definition.SignalId == digital.SignalId).Quality.Name);
        Assert.Contains(digital.SignalId, vm.LastChangeText);
        Assert.Contains("CommunicationLost", vm.LastChangeText);
        Assert.Contains("CLOSED (True)", vm.LastChangeText);
        Assert.Contains(vm.LogEntries, e => e.Message.Contains(digital.SignalId, StringComparison.Ordinal) && e.Message.Contains("CLOSED (True)", StringComparison.Ordinal));
        Assert.False(vm.ApplyCommand.IsRunning);

        // Quality-only edit keeps the value.
        vm.SelectedQuality = "Bad";
        await RunCommandAsync(vm.ApplyCommand, () => digital.QualityName == "Bad", "quality-only apply did not update the row");
        Assert.Equal("CLOSED (True)", digital.ValueText);
        Assert.Equal("Bad", digital.QualityName);
    }

    [Fact]
    public async Task ApplyAnalog_InvalidInput_ShowsValidationError_WithoutChangingState()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-analog-invalid", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel analog = vm.Signals.Single(r => r.IsAnalog);
        vm.SelectedSignal = analog;

        foreach (string invalid in new[] { "abc", "NaN", "Infinity", "-Infinity", "1000.01", "-0.01", "" })
        {
            vm.AnalogInput = invalid;
            vm.ApplyCommand.Execute(null);

            Assert.True(vm.HasValidationMessage, $"Expected validation error for '{invalid}'.");
            Assert.False(string.IsNullOrWhiteSpace(vm.ValidationMessage));
            Assert.Equal("12.50", analog.ValueText);
            Assert.Equal("12.5", service.GetSignals().Single(s => s.Definition.SignalId == analog.SignalId).Value.ToDisplayString());
        }

        // Invalid digital option reaches the same validation path.
        SignalRowViewModel digital = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedSignal = digital;
        vm.SelectedDigitalOption = "not-a-state";
        vm.ApplyCommand.Execute(null);
        Assert.True(vm.HasValidationMessage);
        Assert.Contains("not a valid digital state", vm.ValidationMessage);
        Assert.Equal("OPEN (False)", digital.ValueText);
    }

    [Fact]
    public async Task ApplyAnalog_ValidInput_RoundsToConfiguredDecimals_AndAppliesQuality()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-analog-valid", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel analog = vm.Signals.Single(r => r.IsAnalog);
        vm.SelectedSignal = analog;
        vm.AnalogInput = " 42.255 ";
        vm.SelectedQuality = "OutOfRange";

        await RunCommandAsync(vm.ApplyCommand, () => analog.ValueText == "42.26", "analog apply did not update the row");

        Assert.Equal("42.26", analog.ValueText);
        Assert.Equal("OutOfRange", analog.QualityName);
        Assert.False(vm.HasValidationMessage);
        Assert.Equal(42.26, service.GetSignals().Single(s => s.Definition.SignalId == analog.SignalId).Value.Analog, 6);
        Assert.Equal("OutOfRange", service.GetSignals().Single(s => s.Definition.SignalId == analog.SignalId).Quality.Name);
        Assert.Contains("42.26", vm.LastChangeText);

        // Negative decimal input in the middle of the range is accepted.
        vm.AnalogInput = "-0.125";
        await RunCommandAsync(vm.ApplyCommand, () => vm.HasValidationMessage, "out-of-range negative value should be rejected");
        Assert.Contains("outside the allowed range", vm.ValidationMessage);
        Assert.Equal("42.26", analog.ValueText);
    }

    [Fact]
    public async Task SearchAndKindFilter_Narrow100Signals_AndHandleNoMatches()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-filter", TestConfig.ManySignals(100, port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        Assert.Equal(100, vm.Signals.Count);
        Assert.Equal(100, vm.FilteredSignals.Count);
        Assert.Equal("100 / 100 signals shown", vm.FilteredCountText);
        Assert.Equal("50", vm.DigitalCountText);
        Assert.Equal("50", vm.AnalogCountText);

        vm.SearchText = "current_a";
        Assert.Equal(50, vm.FilteredSignals.Count);
        Assert.All(vm.FilteredSignals, row => Assert.True(row.IsAnalog));
        Assert.Equal("50 / 100 signals shown", vm.FilteredCountText);
        Assert.Null(vm.SelectedSignal); // previous selection no longer matches

        vm.SearchText = "FEEDER-001";
        Assert.Equal(2, vm.FilteredSignals.Count);
        vm.KindFilter = "Digital";
        Assert.Single(vm.FilteredSignals);
        Assert.True(vm.FilteredSignals[0].IsDigital);
        Assert.Equal("1 / 100 signals shown", vm.FilteredCountText);

        vm.SearchText = string.Empty;
        Assert.Equal(50, vm.FilteredSignals.Count);
        vm.KindFilter = "Analog";
        Assert.Equal(50, vm.FilteredSignals.Count);
        Assert.All(vm.FilteredSignals, row => Assert.True(row.IsAnalog));

        vm.KindFilter = "All";
        vm.SearchText = "2001";
        Assert.Single(vm.FilteredSignals);
        Assert.Equal(2001, vm.FilteredSignals[0].Ioa);

        vm.SearchText = "no-such-signal";
        Assert.Empty(vm.FilteredSignals);
        Assert.Equal("0 / 100 signals shown", vm.FilteredCountText);
        Assert.Null(vm.SelectedSignal);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        Assert.False(vm.ResetCommand.CanExecute(null));

        vm.SearchText = string.Empty;
        Assert.Equal(100, vm.FilteredSignals.Count);
        Assert.NotNull(vm.SelectedSignal);
        Assert.True(vm.ApplyCommand.CanExecute(null));

        // A signal change while filtered in place keeps the filter and updates the matching row.
        vm.SearchText = "1001";
        SignalRowViewModel row = Assert.Single(vm.FilteredSignals);
        vm.SelectedSignal = row;
        vm.SelectedDigitalOption = DigitalDisplay.TrueText;
        await RunCommandAsync(vm.ApplyCommand, () => row.ValueText == "CLOSED (True)", "row did not update under active search");
        Assert.Single(vm.FilteredSignals);
        Assert.Equal("1 / 100 signals shown", vm.FilteredCountText);
    }

    [Fact]
    public async Task SaveResetStartStopCommands_WorkThroughTheService()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-commands", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel digital = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedSignal = digital;

        // Apply without saving, then Reset -> falls back to the configured initial value because nothing is persisted.
        vm.SelectedDigitalOption = DigitalDisplay.TrueText;
        await RunCommandAsync(vm.ApplyCommand, () => digital.ValueText == "CLOSED (True)", "digital apply failed");
        await RunCommandAsync(vm.ResetCommand, () => digital.ValueText == "OPEN (False)", "reset did not restore the initial value");
        Assert.Contains(vm.LogEntries, e => e.Message.Contains("reset", StringComparison.OrdinalIgnoreCase));

        // Save persists the state explicitly and updates the last-save display.
        vm.SelectedDigitalOption = DigitalDisplay.TrueText;
        await RunCommandAsync(vm.ApplyCommand, () => digital.ValueText == "CLOSED (True)", "digital apply failed");
        await RunCommandAsync(vm.SaveCommand, () => service.SaveCount == 1 && File.Exists(env.StatePath), "save did not write the state file");
        await TestWait.UntilAsync(() => vm.LastSaveText != "Not saved yet", WaitTimeout, "last save text was not updated");
        Assert.Equal(1, service.SaveCount);

        // Persisted state now holds CLOSED: apply OPEN, Reset -> returns to the persisted CLOSED value.
        vm.SelectedDigitalOption = DigitalDisplay.FalseText;
        await RunCommandAsync(vm.ApplyCommand, () => digital.ValueText == "OPEN (False)", "digital apply failed");
        await RunCommandAsync(vm.ResetCommand, () => digital.ValueText == "CLOSED (True)", "reset did not restore the persisted value");
        Assert.Equal(DigitalDisplay.TrueText, vm.SelectedDigitalOption);

        // Stop / Start toggle the server and the status texts.
        await RunCommandAsync(vm.StopCommand, () => vm.RunningText == "Stopped", "stop did not update running text");
        Assert.False(vm.IsRunning);
        Assert.Equal("IEC 104: Stopped", vm.Iec104StateText);
        Assert.False(vm.StopCommand.CanExecute(null));
        Assert.True(vm.StartCommand.CanExecute(null));

        await RunCommandAsync(vm.StartCommand, () => vm.RunningText == "Running", "start did not update running text");
        Assert.True(vm.IsRunning);
        Assert.Contains($"Listening on 127.0.0.1:{port}", vm.Iec104StateText);
        Assert.True(vm.StopCommand.CanExecute(null));
        Assert.False(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task ReloadCommand_LoadsValidConfig_AndShowsValidationErrorForInvalidConfig()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-reload", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        vm.SelectedSignal = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedDigitalOption = DigitalDisplay.TrueText;
        await RunCommandAsync(vm.ApplyCommand, () => vm.SelectedSignal!.ValueText == "CLOSED (True)", "digital apply failed");
        await RunCommandAsync(vm.SaveCommand, () => service.SaveCount == 1, "save failed");

        // Valid new config with an extra signal.
        SimulatorConfig updated = TestConfig.Config(
            [
                TestConfig.Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS"),
                TestConfig.Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5),
                TestConfig.Digital(1002, "RTU-001.FEEDER-02.BREAKER.STATUS"),
            ],
            port);
        await env.WriteConfigAsync(updated);

        await RunCommandAsync(vm.ReloadCommand, () => vm.Signals.Count == 3, "reload did not replace the signal list");

        Assert.False(vm.HasValidationMessage);
        Assert.Equal("3", vm.ActiveSignalsText);
        Assert.Equal("2", vm.DigitalCountText);
        Assert.Equal("None", vm.LastErrorText);
        Assert.Contains(vm.LogEntries, e => e.Message.Contains("Configuration reloaded", StringComparison.Ordinal));
        // Reload restored the persisted CLOSED state for the unchanged signal.
        Assert.Equal("CLOSED (True)", vm.Signals.Single(r => r.SignalId == "RTU-001.FEEDER-01.BREAKER.STATUS").ValueText);

        // Invalid config (duplicate CA/IOA): runtime untouched, validation + last error shown.
        await env.WriteRawConfigAsync(GuiEnv.DuplicateAddressConfigJson(port));

        vm.ReloadCommand.Execute(null);
        await TestWait.UntilAsync(
            () => vm.HasValidationMessage && vm.ValidationMessage.Contains("duplicate (CA, IOA)", StringComparison.Ordinal),
            WaitTimeout,
            "invalid reload was not reported in ValidationMessage");

        Assert.Contains("duplicate (CA, IOA)", vm.LastErrorText);
        Assert.Equal(3, vm.Signals.Count);
        Assert.Equal(3, vm.FilteredSignals.Count);
        Assert.True(vm.IsRunning);
        Assert.Equal("CLOSED (True)", vm.Signals.Single(r => r.SignalId == "RTU-001.FEEDER-01.BREAKER.STATUS").ValueText);

        // Fixing the file and reloading clears the error and validation message.
        await env.WriteConfigAsync(TestConfig.TwoSignals(port));
        await RunCommandAsync(vm.ReloadCommand, () => vm.Signals.Count == 2, "valid reload after error did not apply");
        Assert.False(vm.HasValidationMessage);
        Assert.Equal("None", vm.LastErrorText);
    }

    [Fact]
    public async Task StorageError_IsSurfacedInLastErrorValidationAndLog()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-storage-error", null, port);
        await env.WriteConfigAsync(TestConfig.TwoSignals(port));
        // Make the state directory impossible to create: a regular file occupies its name.
        string blocker = env.Temp.Combine("blocked-state");
        await File.WriteAllTextAsync(blocker, "not a directory");
        string blockedStatePath = Path.Combine(blocker, "simulator.state.json");

        var service = CreateService(env.ConfigPath, blockedStatePath);
        var vm = new MainWindowViewModel(service);
        await vm.InitializeAsync();
        await using var _ = service;

        // Missing state is normal on first run; loading does not touch the blocked path.
        Assert.True(vm.IsInitialized);
        Assert.True(vm.IsRunning);
        Assert.Equal("None", vm.LastErrorText);
        Assert.False(vm.HasValidationMessage);
        Assert.Equal("OPEN (False)", vm.Signals.Single(r => r.IsDigital).ValueText);

        // Saving fails: the error is shown in LastError, the validation area and the change log; the app keeps working.
        vm.SelectedSignal = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedDigitalOption = DigitalDisplay.TrueText;
        await RunCommandAsync(vm.ApplyCommand, () => vm.SelectedSignal!.ValueText == "CLOSED (True)", "apply failed");

        vm.SaveCommand.Execute(null);
        await TestWait.UntilAsync(
            () => vm.HasValidationMessage && vm.ValidationMessage.Contains("Failed", StringComparison.Ordinal),
            WaitTimeout,
            "save storage error was not shown in ValidationMessage");

        Assert.Contains("Failed to save state", vm.LastErrorText);
        Assert.Contains(vm.LogEntries, e => e.Level == "Error" && e.Message.Contains("Failed to save state", StringComparison.Ordinal));
        Assert.Contains("CLOSED (True)", vm.LastChangeText);
        // In-memory state remains available even though persistence failed.
        Assert.Equal("CLOSED (True)", vm.Signals.Single(r => r.IsDigital).ValueText);

        service.ClearError();
        Assert.Equal("None", vm.LastErrorText);
    }

    [Fact]
    public async Task Initialize_WithInvalidConfig_ShowsValidationMessage_AndDisablesCommands()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-invalid-init", null, port);
        await env.WriteRawConfigAsync(GuiEnv.DuplicateAddressConfigJson(port));

        var service = CreateService(env.ConfigPath, env.StatePath);
        var vm = new MainWindowViewModel(service);
        await vm.InitializeAsync();
        await using var _ = service;

        Assert.False(vm.IsInitialized);
        Assert.False(vm.IsRunning);
        Assert.Equal("Stopped", vm.RunningText);
        Assert.True(vm.HasValidationMessage);
        Assert.Contains("duplicate (CA, IOA)", vm.ValidationMessage);
        Assert.Contains("duplicate (CA, IOA)", vm.LastErrorText);
        Assert.Empty(vm.Signals);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.ReloadCommand.CanExecute(null));
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.False(vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task BackgroundSignalChange_PreservesDirtyEditorInput_ButRefreshesCleanEditor()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-editor-background", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel analog = vm.Signals.Single(r => r.IsAnalog);
        vm.SelectedSignal = analog;
        Assert.Equal("12.50", vm.AnalogInput);

        // Clean editor follows an external change.
        service.ApplyAnalogText(analog.SignalId, "33.0");
        await TestWait.UntilAsync(() => analog.ValueText == "33.00" && vm.AnalogInput == "33.00", WaitTimeout, "clean editor did not follow the external change");

        // User edits are preserved when another external change arrives.
        vm.AnalogInput = "77.5";
        vm.SelectedQuality = "Bad";
        service.ApplyAnalogText(analog.SignalId, "44.0");
        await TestWait.UntilAsync(() => analog.ValueText == "44.00", WaitTimeout, "row did not show the external change");
        Assert.Equal("77.5", vm.AnalogInput);
        Assert.Equal("Bad", vm.SelectedQuality);

        // Applying the preserved input still works as expected.
        await RunCommandAsync(vm.ApplyCommand, () => analog.ValueText == "77.50", "apply after external change failed");
        Assert.Equal("Bad", analog.QualityName);
    }

    [Fact]
    public async Task Reload_WithActiveKindFilter_NeverSelectsHiddenSignal()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-reload-filter", TestConfig.Config(
            [
                TestConfig.Digital(1001, "RTU-001.A"),
                TestConfig.Analog(2001, "RTU-001.B"),
            ],
            port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        vm.KindFilter = "Digital";
        SignalRowViewModel digital = Assert.Single(vm.FilteredSignals);
        vm.SelectedSignal = digital;

        // The signalId "RTU-001.A" becomes analog in the new config, so it is hidden by the Digital filter.
        await env.WriteConfigAsync(TestConfig.Config(
            [
                TestConfig.Analog(2001, "RTU-001.A"),
                TestConfig.Digital(1001, "RTU-001.B"),
            ],
            port));
        await RunCommandAsync(vm.ReloadCommand, () => vm.Signals.Count == 2 && vm.SelectedSignal is not null && vm.SelectedSignal.IsDigital, "reload did not skip the hidden signal");

        Assert.Equal("Digital", vm.KindFilter);
        Assert.NotNull(vm.SelectedSignal);
        Assert.Contains(vm.SelectedSignal, vm.FilteredSignals);
        Assert.True(vm.SelectedSignal!.IsDigital);
        Assert.Equal("RTU-001.B", vm.SelectedSignal.SignalId);
    }

    [Fact]
    public async Task ChangeLog_IsBoundedTo200RowsInTheViewModel()
    {
        int port = TestWait.GetFreePort();
        await using var env = new GuiEnv("vm-log-bound", TestConfig.TwoSignals(port), port);
        var (vm, service) = await CreateInitializedVmAsync(env);
        await using var _ = service;

        SignalRowViewModel digital = vm.Signals.Single(r => r.IsDigital);
        vm.SelectedSignal = digital;
        for (int i = 0; i < 205; i++)
        {
            vm.SelectedDigitalOption = i % 2 == 0 ? DigitalDisplay.TrueText : DigitalDisplay.FalseText;
            vm.ApplyCommand.Execute(null);
        }

        Assert.True(vm.LogEntries.Count <= 200);
        Assert.Equal(200, vm.LogEntries.Count);
        Assert.All(vm.LogEntries, row => Assert.False(string.IsNullOrWhiteSpace(row.DisplayText)));
        Assert.NotNull(service.GetStatus().LastChangeAt);
        Assert.Equal(DigitalDisplay.TrueText, digital.ValueText);
    }
}
