using System.Collections;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Scada.RtuSimulator;
using Scada.RtuSimulator.ViewModels;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Xunit;

namespace Scada.Simulator.Gui.Tests;

/// <summary>
/// Headless Avalonia smoke tests: the real <see cref="MainWindow"/> and its XAML bindings run without a display.
/// Each test drives the actual controls (text boxes, combo boxes, list, buttons) through the ViewModel that talks
/// only to <see cref="SimulatorApplicationService"/>.
/// </summary>
public class HeadlessSmokeTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    private static async Task PumpUntilAsync(Func<bool> condition, string because)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            if (sw.Elapsed >= WaitTimeout)
                throw new TimeoutException($"Timed out after {WaitTimeout.TotalMilliseconds:F0}ms waiting until: {because}");

            await Task.Delay(20);
        }
    }

    private sealed class UiSession : IAsyncDisposable
    {
        private readonly GuiEnv _env;

        private UiSession(GuiEnv env, string? statePath)
        {
            _env = env;
            Service = new SimulatorApplicationService(new SimulatorServiceOptions
            {
                ConfigPath = env.ConfigPath,
                StatePath = statePath ?? env.StatePath,
                AutoSaveDelay = TimeSpan.FromSeconds(30),
            });
            Vm = new MainWindowViewModel(Service, action => Dispatcher.UIThread.Post(action));
            Window = new MainWindow { DataContext = Vm };
            Window.Show();
        }

        public SimulatorApplicationService Service { get; }

        public MainWindowViewModel Vm { get; }

        public MainWindow Window { get; }

        public static async Task<UiSession> OpenAsync(GuiEnv env, string? statePath = null)
        {
            var session = new UiSession(env, statePath);
            await session.Vm.InitializeAsync();
            await PumpUntilAsync(() => session.Vm.IsInitialized || session.Vm.HasValidationMessage, "view model initialization");
            Dispatcher.UIThread.RunJobs();
            return session;
        }

        public T Find<T>(string name)
            where T : Control
            => Window.FindControl<T>(name) ?? throw new InvalidOperationException($"Control '{name}' was not found in MainWindow.");

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Vm.DisposeAsync();
            await _env.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Window_Opens_ShowsStatusAndSignals_AndEditsDigitalAnalogSaveResetStartStop()
    {
        int port = TestWait.GetFreePort();
        var env = new GuiEnv("ui-edit", TestConfig.TwoSignals(port), port);
        await using var ui = await UiSession.OpenAsync(env);

        MainWindow window = ui.Window;
        MainWindowViewModel vm = ui.Vm;

        // --- Status panel ---
        Assert.Equal("Running", ui.Find<TextBlock>("RunningStatusText").Text);
        Assert.Equal(port.ToString(System.Globalization.CultureInfo.InvariantCulture), ui.Find<TextBlock>("TcpPortText").Text);
        Assert.Contains($"Listening on 127.0.0.1:{port}", ui.Find<TextBlock>("Iec104StateText").Text);
        Assert.Equal("0", ui.Find<TextBlock>("ConnectedClientsText").Text);
        Assert.Equal("2", ui.Find<TextBlock>("ActiveSignalsText").Text);
        Assert.Equal("1", ui.Find<TextBlock>("DigitalCountText").Text);
        Assert.Equal("1", ui.Find<TextBlock>("AnalogCountText").Text);
        Assert.Equal("None", ui.Find<TextBlock>("LastErrorText").Text);
        Assert.Equal("None", ui.Find<TextBlock>("LastChangeText").Text);
        Assert.Equal("Not saved yet", ui.Find<TextBlock>("LastSaveText").Text);
        Assert.Equal(env.ConfigPath, ui.Find<TextBlock>("ConfigPathText").Text);
        Assert.Equal(env.StatePath, ui.Find<TextBlock>("StatePathText").Text);
        Assert.Contains("2 signals | 2 active | 1 digital | 1 analog", ui.Find<TextBlock>("SignalSummaryText").Text);

        // --- Signal list bound to the ViewModel collection (digital + analog displayed) ---
        var signalList = ui.Find<ListBox>("SignalList");
        Assert.Same(vm.FilteredSignals, signalList.ItemsSource);
        Assert.Equal(2, ((IList)signalList.ItemsSource!).Count);
        Assert.Equal("2 / 2 signals shown", ui.Find<TextBlock>("FilteredCountText").Text);

        SignalRowViewModel digitalRow = vm.Signals.Single(r => r.IsDigital);
        SignalRowViewModel analogRow = vm.Signals.Single(r => r.IsAnalog);
        Assert.Equal("OPEN (False)", digitalRow.ValueText);
        Assert.Equal("12.50", analogRow.ValueText);

        // First row auto-selected: details panel shows it.
        Assert.Same(digitalRow, vm.SelectedSignal);
        Assert.Equal("RTU-001.FEEDER-01.BREAKER.STATUS", ui.Find<TextBlock>("DetailSignalIdText").Text);
        Assert.Equal("OPEN (False)", ui.Find<TextBlock>("DetailValueText").Text);
        Assert.Equal("Digital", ui.Find<TextBlock>("DetailKindText").Text);
        Assert.True(ui.Find<StackPanel>("DigitalEditorPanel").IsVisible);
        Assert.False(ui.Find<StackPanel>("AnalogEditorPanel").IsVisible);

        // --- Digital edit via the real controls ---
        var digitalEditor = ui.Find<ComboBox>("DigitalEditor");
        var qualityEditor = ui.Find<ComboBox>("QualityEditor");
        var applyButton = ui.Find<Button>("ApplyButton");

        digitalEditor.SelectedItem = DigitalDisplay.TrueText;
        qualityEditor.SelectedItem = "CommunicationLost";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(DigitalDisplay.TrueText, vm.SelectedDigitalOption);
        Assert.Equal("CommunicationLost", vm.SelectedQuality);

        applyButton.Command!.Execute(null);
        await PumpUntilAsync(() => digitalRow.ValueText == "CLOSED (True)", "digital row was not updated after Apply");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("CLOSED (True)", ui.Find<TextBlock>("DetailValueText").Text);
        Assert.Equal("CommunicationLost", ui.Find<TextBlock>("DetailQualityText").Text);
        Assert.Contains("CLOSED (True)", ui.Find<TextBlock>("LastChangeText").Text);
        Assert.Contains("CommunicationLost", ui.Find<TextBlock>("LastChangeText").Text);
        Assert.False(ui.Find<TextBlock>("ValidationErrorText").IsVisible);

        // --- Analog: select via the list, validation error, then valid edit ---
        signalList.SelectedItem = analogRow;
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => ReferenceEquals(vm.SelectedSignal, analogRow), "selecting the analog row in the list did not update the selection");

        Assert.True(ui.Find<StackPanel>("AnalogEditorPanel").IsVisible);
        Assert.False(ui.Find<StackPanel>("DigitalEditorPanel").IsVisible);
        Assert.Equal("12.50", ui.Find<TextBlock>("DetailValueText").Text);
        Assert.Equal("Analog", ui.Find<TextBlock>("DetailKindText").Text);

        var analogEditor = ui.Find<TextBox>("AnalogEditor");
        var validationText = ui.Find<TextBlock>("ValidationErrorText");
        Assert.Equal("12.50", analogEditor.Text);

        analogEditor.Text = "abc";
        Dispatcher.UIThread.RunJobs();
        applyButton.Command.Execute(null);
        await PumpUntilAsync(() => validationText.IsVisible && !string.IsNullOrWhiteSpace(validationText.Text), "validation error was not displayed for non-numeric analog input");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("not a valid number", validationText.Text);
        Assert.Equal("12.50", analogRow.ValueText);
        Assert.Equal("12.50", ui.Find<TextBlock>("DetailValueText").Text);

        analogEditor.Text = "1500";
        Dispatcher.UIThread.RunJobs();
        applyButton.Command.Execute(null);
        await PumpUntilAsync(() => validationText.IsVisible && validationText.Text!.Contains("outside the allowed range", StringComparison.Ordinal), "range validation error was not displayed");
        Assert.Equal("12.50", analogRow.ValueText);

        analogEditor.Text = "42.255";
        qualityEditor.SelectedItem = "OutOfRange";
        Dispatcher.UIThread.RunJobs();
        applyButton.Command.Execute(null);
        await PumpUntilAsync(() => analogRow.ValueText == "42.26", "valid analog edit was not applied");
        await PumpUntilAsync(() => !validationText.IsVisible, "validation message was not cleared after a valid apply");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("42.26", ui.Find<TextBlock>("DetailValueText").Text);
        Assert.Equal("OutOfRange", ui.Find<TextBlock>("DetailQualityText").Text);
        Assert.Equal("OutOfRange", analogRow.QualityName);

        // --- Save (explicit) through the toolbar button ---
        ui.Find<Button>("SaveButton").Command!.Execute(null);
        await PumpUntilAsync(() => ui.Service.SaveCount == 1 && File.Exists(env.StatePath), "Save button did not write the state file");
        await PumpUntilAsync(() => ui.Find<TextBlock>("LastSaveText").Text != "Not saved yet", "LastSaveText was not refreshed");
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("State saved", string.Join("\n", vm.LogEntries.Select(e => e.Message)));
        var changeLogList = ui.Find<ListBox>("ChangeLogList");
        Assert.Same(vm.LogEntries, changeLogList.ItemsSource);
        Assert.Contains(vm.LogEntries, e => e.Message.Contains("signal_changed", StringComparison.Ordinal) || e.DisplayText.Contains("42.26", StringComparison.Ordinal));

        // --- Reset selected digital signal to the persisted state (CLOSED) ---
        signalList.SelectedItem = digitalRow;
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => ReferenceEquals(vm.SelectedSignal, digitalRow), "reselecting digital row failed");
        digitalEditor.SelectedItem = DigitalDisplay.FalseText;
        Dispatcher.UIThread.RunJobs();
        applyButton.Command.Execute(null);
        await PumpUntilAsync(() => digitalRow.ValueText == "OPEN (False)", "digital change before reset failed");

        ui.Find<Button>("ResetButton").Command!.Execute(null);
        await PumpUntilAsync(() => digitalRow.ValueText == "CLOSED (True)", "Reset button did not restore the persisted state");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("CLOSED (True)", ui.Find<TextBlock>("DetailValueText").Text);
        Assert.Contains(vm.LogEntries, e => e.Message.Contains("reset", StringComparison.OrdinalIgnoreCase));

        // --- Stop / Start via toolbar buttons ---
        ui.Find<Button>("StopButton").Command!.Execute(null);
        await PumpUntilAsync(() => ui.Find<TextBlock>("RunningStatusText").Text == "Stopped", "Stop did not update the running status text");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("IEC 104: Stopped", ui.Find<TextBlock>("Iec104StateText").Text);

        ui.Find<Button>("StartButton").Command!.Execute(null);
        await PumpUntilAsync(() => ui.Find<TextBlock>("RunningStatusText").Text == "Running", "Start did not update the running status text");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains($"Listening on 127.0.0.1:{port}", ui.Find<TextBlock>("Iec104StateText").Text);
        Assert.Equal("0", ui.Find<TextBlock>("ConnectedClientsText").Text);
    }

    [AvaloniaFact]
    public async Task Window_With100Signals_SearchBoxAndKindFilter_WorkThroughBindings()
    {
        int port = TestWait.GetFreePort();
        var env = new GuiEnv("ui-100", TestConfig.ManySignals(100, port), port);
        await using var ui = await UiSession.OpenAsync(env);

        MainWindowViewModel vm = ui.Vm;
        var signalList = ui.Find<ListBox>("SignalList");
        var searchBox = ui.Find<TextBox>("SearchBox");
        var kindFilterBox = ui.Find<ComboBox>("KindFilterBox");
        var filteredCountText = ui.Find<TextBlock>("FilteredCountText");

        Assert.Equal(100, vm.Signals.Count);
        Assert.Same(vm.FilteredSignals, signalList.ItemsSource);
        Assert.Equal(100, ((IList)signalList.ItemsSource!).Count);
        Assert.Equal("50", ui.Find<TextBlock>("DigitalCountText").Text);
        Assert.Equal("50", ui.Find<TextBlock>("AnalogCountText").Text);
        Assert.Contains("100 signals | 100 active | 50 digital | 50 analog", ui.Find<TextBlock>("SignalSummaryText").Text);

        searchBox.Text = "CURRENT_A";
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 50, "search box did not filter the list to 50 analog signals");
        Assert.Equal(50, ((IList)signalList.ItemsSource!).Count);
        Assert.All(vm.FilteredSignals, row => Assert.True(row.IsAnalog));
        Assert.Equal("50 / 100 signals shown", filteredCountText.Text);

        kindFilterBox.SelectedItem = "Digital";
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 0, "kind filter did not combine with the search text");
        Assert.Equal("0 / 100 signals shown", filteredCountText.Text);

        searchBox.Text = "FEEDER-001";
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 1, "FEEDER-001 + Digital did not match exactly one signal");
        Assert.True(vm.FilteredSignals[0].IsDigital);
        Assert.Equal("1 / 100 signals shown", filteredCountText.Text);

        searchBox.Text = string.Empty;
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 50, "clearing the search did not restore the Digital filter");

        kindFilterBox.SelectedItem = "Analog";
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 50 && vm.FilteredSignals.All(r => r.IsAnalog), "Analog filter was not applied");

        kindFilterBox.SelectedItem = "All";
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 100, "All filter did not restore all 100 signals");

        // Edit one signal among 100 while filtered.
        searchBox.Text = "2001";
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => vm.FilteredSignals.Count == 1, "IOA search 2001 did not match one signal");
        SignalRowViewModel row = vm.FilteredSignals[0];
        signalList.SelectedItem = row;
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => ReferenceEquals(vm.SelectedSignal, row), "selecting filtered row failed");

        var analogEditor = ui.Find<TextBox>("AnalogEditor");
        analogEditor.Text = "55.5";
        Dispatcher.UIThread.RunJobs();
        ui.Find<Button>("ApplyButton").Command!.Execute(null);
        await PumpUntilAsync(() => row.ValueText == "55.50", "editing a filtered signal did not update the row");
        Assert.Single(vm.FilteredSignals);
        Assert.Single(((IEnumerable)signalList.ItemsSource!).Cast<object>());
        Assert.Equal("1 / 100 signals shown", filteredCountText.Text);
    }

    [AvaloniaFact]
    public async Task Window_DisplaysStorageErrorAndReloadValidationError_AndRecoversAfterReload()
    {
        int port = TestWait.GetFreePort();
        var env = new GuiEnv("ui-errors", null, port);
        await env.WriteConfigAsync(TestConfig.TwoSignals(port));
        string blocker = env.Temp.Combine("blocked-state");
        await File.WriteAllTextAsync(blocker, "not a directory");
        string blockedStatePath = Path.Combine(blocker, "simulator.state.json");

        await using var ui = await UiSession.OpenAsync(env, blockedStatePath);
        MainWindowViewModel vm = ui.Vm;

        Assert.True(vm.IsInitialized);
        Assert.Equal("Running", ui.Find<TextBlock>("RunningStatusText").Text);
        Assert.Equal("None", ui.Find<TextBlock>("LastErrorText").Text);

        var signalList = ui.Find<ListBox>("SignalList");
        var digitalEditor = ui.Find<ComboBox>("DigitalEditor");
        var applyButton = ui.Find<Button>("ApplyButton");
        var saveButton = ui.Find<Button>("SaveButton");
        var reloadButton = ui.Find<Button>("ReloadButton");
        var validationText = ui.Find<TextBlock>("ValidationErrorText");
        var lastErrorText = ui.Find<TextBlock>("LastErrorText");

        SignalRowViewModel digitalRow = vm.Signals.Single(r => r.IsDigital);
        signalList.SelectedItem = digitalRow;
        Dispatcher.UIThread.RunJobs();
        await PumpUntilAsync(() => ReferenceEquals(vm.SelectedSignal, digitalRow), "digital selection failed");
        digitalEditor.SelectedItem = DigitalDisplay.TrueText;
        Dispatcher.UIThread.RunJobs();
        applyButton.Command!.Execute(null);
        await PumpUntilAsync(() => digitalRow.ValueText == "CLOSED (True)", "digital change failed");

        // Saving to the blocked state path fails and must be surfaced in the GUI (validation area, status, log).
        saveButton.Command!.Execute(null);
        await PumpUntilAsync(
            () => validationText.IsVisible && validationText.Text!.Contains("Failed", StringComparison.Ordinal),
            "storage error was not displayed in the validation area");
        await PumpUntilAsync(() => lastErrorText.Text!.Contains("Failed to save state", StringComparison.Ordinal), "storage error was not displayed in LastError");
        Dispatcher.UIThread.RunJobs();

        Assert.Contains(ui.Vm.LogEntries, e => e.Level == "Error" && e.Message.Contains("Failed to save state", StringComparison.Ordinal));
        Assert.Equal("CLOSED (True)", digitalRow.ValueText);

        // Reload with an invalid configuration: error is shown, runtime stays untouched.
        await env.WriteRawConfigAsync(GuiEnv.DuplicateAddressConfigJson(port));

        reloadButton.Command!.Execute(null);
        await PumpUntilAsync(
            () => validationText.IsVisible && validationText.Text!.Contains("duplicate (CA, IOA)", StringComparison.Ordinal),
            "invalid reload was not displayed in the validation area");
        await PumpUntilAsync(() => lastErrorText.Text!.Contains("duplicate (CA, IOA)", StringComparison.Ordinal), "invalid reload was not displayed in LastError");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Running", ui.Find<TextBlock>("RunningStatusText").Text);
        Assert.Equal(2, vm.Signals.Count);
        Assert.Equal(2, ((IList)signalList.ItemsSource!).Count);
        Assert.Equal("CLOSED (True)", vm.Signals.Single(r => r.SignalId == digitalRow.SignalId).ValueText);

        // Reload with a valid configuration recovers: new list is shown, errors are cleared, logging continues.
        await env.WriteConfigAsync(TestConfig.Config(
            [
                TestConfig.Digital(1001, "RTU-001.FEEDER-01.BREAKER.STATUS"),
                TestConfig.Analog(2001, "RTU-001.FEEDER-01.CURRENT_A", initialValue: 12.5),
                TestConfig.Digital(1002, "RTU-001.FEEDER-02.BREAKER.STATUS"),
            ],
            port));

        reloadButton.Command!.Execute(null);
        await PumpUntilAsync(() => vm.Signals.Count == 3 && !validationText.IsVisible, "valid reload did not update the list and clear the validation message");
        await PumpUntilAsync(() => lastErrorText.Text == "None", "valid reload did not clear LastError");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(3, ((IList)signalList.ItemsSource!).Count);
        Assert.Equal("3", ui.Find<TextBlock>("ActiveSignalsText").Text);
        Assert.Equal("2", ui.Find<TextBlock>("DigitalCountText").Text);
        Assert.Equal("1", ui.Find<TextBlock>("AnalogCountText").Text);
        Assert.Equal("Running", ui.Find<TextBlock>("RunningStatusText").Text);
        Assert.Contains(vm.LogEntries, e => e.Message.Contains("Configuration reloaded", StringComparison.Ordinal));
    }
}
