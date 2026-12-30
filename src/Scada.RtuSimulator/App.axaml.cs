using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Scada.Core;
using Scada.RtuSimulator.ViewModels;
using Scada.Simulator.Application;

namespace Scada.RtuSimulator;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            GuiStartupOptions startup = Program.GuiOptions;
            var serviceOptions = new SimulatorServiceOptions
            {
                ConfigPath = startup.ConfigPath,
                StatePath = startup.StatePath,
            };

            // Diagnostics go to stderr only; the GUI uses the application service and its bounded in-memory log.
            var log = new TextWriterPhase0Log(Console.Error);
            var service = new SimulatorApplicationService(serviceOptions, log);
            var viewModel = new MainWindowViewModel(service, action => Dispatcher.UIThread.Post(action));
            var window = new MainWindow { DataContext = viewModel };

            desktop.MainWindow = window;
            window.Opened += async (_, _) => await viewModel.InitializeAsync().ConfigureAwait(true);

            // Dispose asynchronously before exiting instead of blocking the UI thread on shutdown I/O.
            int closingState = 0;
            window.Closing += async (_, e) =>
            {
                if (closingState == 2)
                    return;
                e.Cancel = true;
                if (closingState == 1)
                    return;

                closingState = 1;
                try
                {
                    await viewModel.DisposeAsync().ConfigureAwait(true);
                }
                finally
                {
                    closingState = 2;
                    desktop.Shutdown();
                }
            };
            // Fallback for exits that do not go through the main window's Closing event.
            desktop.Exit += (_, _) =>
            {
                if (closingState != 2)
                    viewModel.DisposeAsync().AsTask().GetAwaiter().GetResult();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
